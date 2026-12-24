package main

import (
	"context"
	_ "embed"
	"net"
	"net/http"
	"net/url"
	"strings"
	"time"

	"tailscale.com/net/tshttpproxy"
)

// tsnet's SystemDial cannot intercept DERP dials to addresses from its map.
// Use tsnet's CONNECT support to place those TLS streams on the same synthetic
// destination as appliance provider traffic. Envoy authorizes the actual SNI
// independently, then resolves it against the public-only destination filter.
// Neither CONNECT nor the peer can select the adapter's network destination.
const envoyTLS = "198.18.250.250:443"

//go:embed tailscale-hosts.txt
var providerHosts string

func startEgressAdapter() (*http.Server, error) {
	listener, err := net.Listen("tcp4", "127.0.0.1:0")
	if err != nil {
		return nil, err
	}
	endpoint := &url.URL{Scheme: "http", Host: listener.Addr().String()}
	if err := tshttpproxy.SetProxyFunc(func(*url.URL) (*url.URL, error) { return endpoint, nil }); err != nil {
		listener.Close()
		return nil, err
	}
	dialer := net.Dialer{Timeout: connectTimeout}
	server := &http.Server{
		ReadHeaderTimeout: 5 * time.Second,
		MaxHeaderBytes:    8192,
		Handler:           egressAdapter(dialer.DialContext),
	}
	go server.Serve(listener)
	return server, nil
}

func egressAdapter(dial func(context.Context, string, string) (net.Conn, error)) http.Handler {
	allowed := make(map[string]bool)
	for _, host := range strings.Fields(providerHosts) {
		allowed[host+":443"] = true
	}
	return http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if r.Method != http.MethodConnect || !allowed[r.RequestURI] || r.ContentLength != 0 || len(r.TransferEncoding) != 0 {
			w.WriteHeader(http.StatusForbidden)
			return
		}
		upstream, err := dial(r.Context(), "tcp4", envoyTLS)
		if err != nil {
			w.WriteHeader(http.StatusBadGateway)
			return
		}
		defer upstream.Close()
		client, buffer, err := http.NewResponseController(w).Hijack()
		if err != nil {
			return
		}
		defer client.Close()
		// tsnet completes CONNECT before sending the TLS client hello.
		if buffer.Reader.Buffered() != 0 {
			return
		}
		if _, err = client.Write([]byte("HTTP/1.1 200 Connection Established\r\n\r\n")); err != nil {
			return
		}
		bridge(r.Context(), client, upstream)
	})
}
