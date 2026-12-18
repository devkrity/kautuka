//go:build linux && kautuka_tailnet_test

package main

import (
	"context"
	"crypto/sha256"
	"crypto/tls"
	"crypto/x509"
	"fmt"
	"io"
	"net"
	"net/http"
	"net/http/httptest"
	"net/url"
	"path/filepath"
	"sync/atomic"
	"testing"
	"time"

	"tailscale.com/derp/derpserver"
	"tailscale.com/feature/buildfeatures"
	"tailscale.com/tailcfg"
	"tailscale.com/tsnet"
	"tailscale.com/tstest/integration/testcontrol"
	"tailscale.com/types/key"
	"tailscale.com/types/logger"
)

// Both tsnet peers are real. Only the coordination service, DERP region and
// Gateway response are fixtures. The control server trusts requested tags.
func TestEmbeddedTailnet(t *testing.T) {
	if buildfeatures.HasUDPTransport || buildfeatures.HasNATTraversal || !buildfeatures.HasUseProxy {
		t.Fatal("use the RemoteHost build tags")
	}
	ctx, cancel := context.WithTimeout(t.Context(), 30*time.Second)
	defer cancel()
	region := derpserver.New(key.NewNode(), logger.Discard)
	t.Cleanup(func() { region.Close() })
	relay := httptest.NewUnstartedServer(derpserver.Handler(region))
	relay.TLS = &tls.Config{Certificates: []tls.Certificate{relayCertificate(t, "derp1f.tailscale.com")}, MinVersion: tls.VersionTLS13}
	relay.StartTLS()
	t.Cleanup(relay.Close)
	destination := throughEnvoy(t, relay.Listener.Addr())
	var hops atomic.Int64
	proxy := httptest.NewServer(egressAdapter(func(c context.Context, network, address string) (net.Conn, error) {
		if address != envoyTLS {
			return nil, fmt.Errorf("unexpected target %s", address)
		}
		hops.Add(1)
		return (&net.Dialer{}).DialContext(c, network, destination)
	}))
	t.Cleanup(proxy.Close)
	endpoint, err := url.Parse(proxy.URL)
	if err != nil {
		t.Fatal(err)
	}
	testProxy.Store(endpoint)
	if err := configureTestProxy(); err != nil {
		t.Fatal(err)
	}
	node := &tailcfg.DERPNode{Name: "t1", RegionID: 1, HostName: "derp1f.tailscale.com", IPv4: "127.0.0.1", IPv6: "none", STUNPort: -1, DERPPort: 443,
		CertName: fmt.Sprintf("sha256-raw:%x", sha256.Sum256(relay.Certificate().Raw))}
	control := &testcontrol.Server{
		TagOwners:      map[string][]string{serverTag: nil, mobileTag: nil},
		MagicDNSDomain: "kautuka.test", Logf: logger.Discard,
		DERPMap: &tailcfg.DERPMap{Regions: map[tailcfg.DERPRegionID]*tailcfg.DERPRegion{
			1: {RegionID: 1, RegionCode: "test", Nodes: []*tailcfg.DERPNode{node}},
		}},
	}
	control.HTTPTestServer = httptest.NewServer(control)
	t.Cleanup(control.HTTPTestServer.Close)
	start := func(host, tag string) (*tsnet.Server, string) {
		s := &tsnet.Server{Dir: t.TempDir(), ControlURL: control.HTTPTestServer.URL, Hostname: host, AdvertiseTags: []string{tag}, UserLogf: logger.Discard, Logf: logger.Discard}
		t.Cleanup(func() { s.Close() })
		st, e := s.Up(ctx)
		if e != nil {
			t.Fatalf("%s: %v", host, e)
		}
		if st.Self.Tags == nil || st.Self.Tags.Len() != 1 || st.Self.Tags.At(0) != tag {
			t.Fatal("unexpected network role")
		}
		return s, st.TailscaleIPs[0].String()
	}
	host, ip := start("kautuka", serverTag)
	phone, _ := start("kautuka-mobile", mobileTag)
	gateway := httptest.NewUnstartedServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if r.URL.Path != "/api/narad/v1/sessions" {
			http.NotFound(w, r)
			return
		}
		io.WriteString(w, "private session directory")
	}))
	gateway.Listener.Close()
	socket := filepath.Join(t.TempDir(), "g.sock")
	gateway.Listener, err = net.Listen("unix", socket)
	if err != nil {
		t.Fatal(err)
	}
	clientCertificate := relayCertificate(t, "phone.test")
	phoneRoot, err := x509.ParseCertificate(clientCertificate.Certificate[0])
	if err != nil {
		t.Fatal(err)
	}
	clients := x509.NewCertPool()
	clients.AddCert(phoneRoot)
	gateway.TLS = &tls.Config{MinVersion: tls.VersionTLS13, ClientAuth: tls.RequireAndVerifyClientCert, ClientCAs: clients, Certificates: []tls.Certificate{relayCertificate(t, "kautuka.internal")}}
	gateway.StartTLS()
	defer gateway.Close()
	allow, err := mobileAdmission(host)
	if err != nil {
		t.Fatal(err)
	}
	listener, err := host.Listen("tcp", ":443")
	if err != nil {
		t.Fatal(err)
	}
	stopped := make(chan error, 1)
	go func() {
		stopped <- serve(ctx, listener, socket, allow)
	}()
	defer func() { cancel(); <-stopped }()
	roots := x509.NewCertPool()
	roots.AddCert(gateway.Certificate())
	tr := &http.Transport{TLSClientConfig: &tls.Config{MinVersion: tls.VersionTLS13, RootCAs: roots, ServerName: "kautuka.internal", Certificates: []tls.Certificate{clientCertificate}},
		DialContext: func(c context.Context, _, _ string) (net.Conn, error) {
			return phone.Dial(c, "tcp", net.JoinHostPort(ip, "443"))
		}}
	defer tr.CloseIdleConnections()
	req, _ := http.NewRequestWithContext(ctx, http.MethodGet, "https://kautuka.internal/api/narad/v1/sessions", nil)
	res, err := tr.RoundTrip(req)
	if err != nil {
		t.Fatalf("directory request through %d proxied connections: %v", hops.Load(), err)
	}
	defer res.Body.Close()
	data, err := io.ReadAll(res.Body)
	if err != nil || string(data) != "private session directory" || hops.Load() < 2 {
		t.Fatalf("unexpected response through %d connections: %v", hops.Load(), err)
	}
	t.Logf("private TLS response via %d proxied connections", hops.Load())
}
