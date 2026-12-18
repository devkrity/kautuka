package main

import (
	"context"
	"io"
	"net"
	"sync"
	"time"
)

const (
	maxConnections = 64
	connectTimeout = 5 * time.Second
	drainTimeout   = 15 * time.Second
)

// serve owns the listener and closes every active connection on exit. No peer
// input (including Host, SNI, CONNECT or forwarding headers) selects a target.
func serve(ctx context.Context, listener net.Listener, socket string, allow func(context.Context, string) bool) error {
	ctx, cancel := context.WithCancel(ctx)
	stop := context.AfterFunc(ctx, func() { listener.Close() })
	defer stop()

	var active sync.WaitGroup
	defer active.Wait()
	defer cancel() // Unblock both copies before waiting, even on Accept failure.
	slots := make(chan struct{}, maxConnections)
	for {
		peer, err := listener.Accept()
		if err != nil {
			if ctx.Err() != nil {
				return nil
			}
			return err
		}
		select {
		case slots <- struct{}{}:
			active.Go(func() {
				defer func() { <-slots }()
				defer peer.Close()
				if !allow(ctx, peer.RemoteAddr().String()) {
					return
				}
				dialer := net.Dialer{Timeout: connectTimeout}
				gateway, err := dialer.DialContext(ctx, "unix", socket)
				if err != nil {
					return // Gateway may be restarting. Never try a different listener.
				}
				defer gateway.Close()
				bridge(ctx, peer, gateway)
			})
		default:
			peer.Close()
		}
	}
}

// TLS terminates at Gateway. Forward ciphertext without parsing or logging it.
// A client may finish writing before the last bytes of a response have arrived.
func bridge(ctx context.Context, a, b net.Conn) {
	closeBoth := func() {
		a.Close()
		b.Close()
	}
	stop := context.AfterFunc(ctx, closeBoth)
	defer stop()
	done := make(chan struct{})
	pump := func(dst, src net.Conn) {
		_, err := io.Copy(dst, src)
		if writer, ok := dst.(interface{ CloseWrite() error }); err != nil || !ok || writer.CloseWrite() != nil {
			closeBoth()
		}
		done <- struct{}{}
	}

	go pump(a, b)
	go pump(b, a)
	<-done
	timer := time.AfterFunc(drainTimeout, closeBoth)
	defer timer.Stop()
	<-done
}
