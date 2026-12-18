package main

import (
	"context"
	"crypto/ecdsa"
	"crypto/elliptic"
	"crypto/rand"
	"crypto/sha256"
	"crypto/tls"
	"crypto/x509"
	"errors"
	"fmt"
	"math/big"
	"net"
	"net/http"
	"net/http/httptest"
	"net/url"
	"sync"
	"sync/atomic"
	"testing"
	"time"

	"tailscale.com/derp/derphttp"
	"tailscale.com/net/netmon"
	"tailscale.com/net/tshttpproxy"
	"tailscale.com/tailcfg"
)

// The upstream proxy resolver can only be installed once per process.
var testProxy atomic.Pointer[url.URL]
var configureTestProxy = sync.OnceValue(func() error {
	return tshttpproxy.SetProxyFunc(func(target *url.URL) (*url.URL, error) {
		if target.Hostname() == "127.0.0.1" {
			return nil, nil
		} // local testcontrol
		return testProxy.Load(), nil
	})
})

// Exercise the upstream DERP client's real dial path with an explicit map IP.
// Both ends stay on loopback. Only the test substitutes the synthetic Envoy hop.
func TestDERPClientUsesAdapterEvenWithMapIP(t *testing.T) {
	const hostname = "derp1f.tailscale.com"
	target := httptest.NewUnstartedServer(http.NotFoundHandler())
	target.TLS = &tls.Config{Certificates: []tls.Certificate{relayCertificate(t, hostname)}, MinVersion: tls.VersionTLS13}
	target.StartTLS()
	defer target.Close()
	destination := throughEnvoy(t, target.Listener.Addr())
	adapter := httptest.NewServer(egressAdapter(func(ctx context.Context, network, address string) (net.Conn, error) {
		if network != "tcp4" || address != envoyTLS {
			return nil, errors.New("unexpected target")
		}
		return (&net.Dialer{}).DialContext(ctx, "tcp4", destination)
	}))
	defer adapter.Close()
	endpoint, err := url.Parse(adapter.URL)
	if err != nil {
		t.Fatal(err)
	}
	testProxy.Store(endpoint)
	if err := configureTestProxy(); err != nil {
		t.Fatal(err)
	}
	c := derphttp.NewNetcheckClient(func(string, ...any) {}, netmon.NewStatic())
	node := &tailcfg.DERPNode{HostName: hostname, IPv4: "127.0.0.1", IPv6: "none",
		CertName: fmt.Sprintf("sha256-raw:%x", sha256.Sum256(target.Certificate().Raw))}
	ctx, cancel := context.WithTimeout(t.Context(), 5*time.Second)
	defer cancel()
	conn, closeConn, _, err := c.DialRegionTLS(ctx, &tailcfg.DERPRegion{RegionID: 1, Nodes: []*tailcfg.DERPNode{node}})
	if err != nil {
		t.Fatal(err)
	}
	defer closeConn.Close()
	if conn.ConnectionState().ServerName != node.HostName {
		t.Fatal("upstream TLS SNI was lost")
	}
}

func TestOnlyReviewedControlAndRelayNamesReachEnvoy(t *testing.T) {
	for _, tc := range []struct {
		method, target string
		allow          bool
	}{
		{"CONNECT", "derp1f.tailscale.com:443", true},
		{"CONNECT", "controlplane.tailscale.com:443", true},
		{"CONNECT", "login.tailscale.com:443", true},
		{"CONNECT", "derp999z.tailscale.com:443", false},
		{"CONNECT", "127.0.0.1:443", false},
		{"CONNECT", "derp1f.tailscale.com:80", false},
		{"CONNECT", "derp1f.tailscale.com.example.com:443", false},
		{"GET", "/api", false},
	} {
		dialed := false
		handler := egressAdapter(func(ctx context.Context, network, address string) (net.Conn, error) {
			dialed = true
			if network != "tcp4" || address != "198.18.250.250:443" {
				t.Fatal("unexpected destination")
			}
			return nil, errors.New("boundary unavailable")
		})
		w := httptest.NewRecorder()
		handler.ServeHTTP(w, httptest.NewRequest(tc.method, tc.target, nil))
		if dialed != tc.allow || (dialed && w.Code != http.StatusBadGateway) || (!dialed && w.Code != http.StatusForbidden) {
			t.Errorf("unexpected egress for %s %s, status %d", tc.method, tc.target, w.Code)
		}
	}
}

func relayCertificate(t *testing.T, hostname string) tls.Certificate {
	t.Helper()
	key, err := ecdsa.GenerateKey(elliptic.P256(), rand.Reader)
	if err != nil {
		t.Fatal(err)
	}
	template := &x509.Certificate{SerialNumber: big.NewInt(1), DNSNames: []string{hostname}, NotBefore: time.Now().Add(-time.Minute), NotAfter: time.Now().Add(time.Hour)}
	der, err := x509.CreateCertificate(rand.Reader, template, template, &key.PublicKey, key)
	if err != nil {
		t.Fatal(err)
	}
	return tls.Certificate{Certificate: [][]byte{der}, PrivateKey: key}
}
