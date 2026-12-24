package main

import (
	"bytes"
	"context"
	"io"
	"net"
	"testing"
	"time"
)

func startRelay(t *testing.T, socket string, allowed bool) (string, func()) {
	t.Helper()
	ctx, cancel := context.WithCancel(t.Context())
	listener, err := net.Listen("tcp4", "127.0.0.1:0")
	if err != nil {
		cancel()
		t.Fatal(err)
	}
	stopped := make(chan error, 1)
	go func() { stopped <- serve(ctx, listener, socket, func(context.Context, string) bool { return allowed }) }()
	t.Cleanup(func() {
		cancel()
		select {
		case err := <-stopped:
			if err != nil {
				t.Fatal(err)
			}
		case <-time.After(5 * time.Second):
			t.Fatal("active connections blocked shutdown")
		}
	})
	return listener.Addr().String(), cancel
}

func dialClient(t *testing.T, address string) *net.TCPConn {
	t.Helper()
	conn, err := net.DialTimeout("tcp4", address, time.Second)
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { conn.Close() })
	if err := conn.SetDeadline(time.Now().Add(5 * time.Second)); err != nil {
		t.Fatal(err)
	}
	return conn.(*net.TCPConn)
}

func receive(t *testing.T, conn net.Conn, expected []byte) {
	t.Helper()
	got := make([]byte, len(expected))
	if _, err := io.ReadFull(conn, got); err != nil {
		t.Fatal(err)
	}
	if !bytes.Equal(got, expected) {
		t.Fatalf("received %d altered bytes", len(got))
	}
}

func requireClosed(t *testing.T, conn net.Conn) {
	t.Helper()
	_, err := conn.Read(make([]byte, 1))
	if err == nil {
		t.Fatal("connection still delivering data")
	}
	if e, ok := err.(net.Error); ok && e.Timeout() {
		t.Fatal("connection was left open")
	}
}

func TestRelayIsOpaqueAndRecoversAfterGatewayRestart(t *testing.T) {
	t.Chdir(t.TempDir()) // Keep AF_UNIX paths below the platform limit.
	socket := "g.sock"
	address, cancel := startRelay(t, socket, true)
	requireClosed(t, dialClient(t, address))

	gateway, err := net.ListenUnix("unix", &net.UnixAddr{Name: socket, Net: "unix"})
	if err != nil {
		t.Fatal(err)
	}
	defer gateway.Close()
	blocked, _ := startRelay(t, socket, false)
	requireClosed(t, dialClient(t, blocked))
	gateway.SetDeadline(time.Now().Add(5 * time.Second))
	client := dialClient(t, address)
	upstream, err := gateway.AcceptUnix()
	if err != nil {
		t.Fatal(err)
	}
	defer upstream.Close()
	upstream.SetDeadline(time.Now().Add(5 * time.Second))
	request := []byte("\x16\x03\x01\x00\xffCONNECT ignored.invalid HTTP/1.1\r\nHost: ignored.invalid\r\n\r\n")
	if _, err := client.Write(request); err != nil {
		t.Fatal(err)
	}
	receive(t, upstream, request)
	response := []byte("\x17\x03\x03\x00\xff")
	if _, err := upstream.Write(response); err != nil {
		t.Fatal(err)
	}
	receive(t, client, response)
	cancel()
	requireClosed(t, upstream)
	requireClosed(t, client)
}

func TestConnectionLimitAndHalfClose(t *testing.T) {
	t.Chdir(t.TempDir())
	socket := "g.sock"
	gateway, err := net.ListenUnix("unix", &net.UnixAddr{Name: socket, Net: "unix"})
	if err != nil {
		t.Fatal(err)
	}
	defer gateway.Close()
	gateway.SetDeadline(time.Now().Add(10 * time.Second))
	address, _ := startRelay(t, socket, true)
	var client *net.TCPConn
	var upstream *net.UnixConn
	for range maxConnections {
		client = dialClient(t, address)
		upstream, err = gateway.AcceptUnix()
		if err != nil {
			t.Fatal(err)
		}
		defer upstream.Close()
	}
	requireClosed(t, dialClient(t, address))
	upstream.SetDeadline(time.Now().Add(5 * time.Second))
	if err := client.CloseWrite(); err != nil {
		t.Fatal(err)
	}
	if _, err := upstream.Read(make([]byte, 1)); err != io.EOF {
		t.Fatalf("client EOF was not forwarded: %v", err)
	}
	if _, err := upstream.Write([]byte("last reply")); err != nil {
		t.Fatal(err)
	}
	receive(t, client, []byte("last reply"))
}
