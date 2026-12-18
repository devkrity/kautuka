package mobiletransport

import (
	"bytes"
	"context"
	"crypto/ecdsa"
	"crypto/elliptic"
	"crypto/rand"
	"crypto/tls"
	"crypto/x509"
	"io"
	"math/big"
	"net"
	"net/http"
	"net/http/httptest"
	"testing"
	"time"
)

type testSigner struct{ key *ecdsa.PrivateKey }

func (k testSigner) SignDigest(b []byte) ([]byte, error) {
	return ecdsa.SignASN1(rand.Reader, k.key, b)
}

func identity(t *testing.T) ([]byte, *ecdsa.PrivateKey) {
	t.Helper()
	key, err := ecdsa.GenerateKey(elliptic.P256(), rand.Reader)
	if err != nil {
		t.Fatal(err)
	}
	c := &x509.Certificate{SerialNumber: big.NewInt(1), DNSNames: []string{"kautuka.internal"}, NotBefore: time.Now().Add(-time.Hour), NotAfter: time.Now().Add(time.Hour), KeyUsage: x509.KeyUsageDigitalSignature}
	der, err := x509.CreateCertificate(rand.Reader, c, c, &key.PublicKey, key)
	if err != nil {
		t.Fatal(err)
	}
	return der, key
}

type response struct {
	status int
	data   string
}

func (r *response) Headers(status int, _ string) { r.status = status }
func (r *response) Chunk(data []byte) error      { r.data += string(data); return nil }

func TestMutualTLSAndCancellation(t *testing.T) {
	gateway, key := identity(t)
	device, mobile := identity(t)
	server := httptest.NewUnstartedServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if string(r.TLS.PeerCertificates[0].Raw) != string(device) || r.TLS.Version != tls.VersionTLS13 || r.Host != "kautuka.internal" {
			t.Error("wrong identity")
		}
		w.Write([]byte("data: "))
		w.(http.Flusher).Flush()
		w.Write([]byte("ok\n\n"))
	}))
	server.TLS = &tls.Config{Certificates: []tls.Certificate{{Certificate: [][]byte{gateway}, PrivateKey: key}}, ClientAuth: tls.RequireAnyClientCert}
	server.StartTLS()
	defer server.Close()
	for _, correct := range []bool{true, false} {
		pin := gateway
		if !correct {
			pin, _ = identity(t)
		}
		pinInput, deviceInput := bytes.Clone(pin), bytes.Clone(device)
		cfg, err := installationTLS(pinInput, deviceInput, testSigner{mobile})
		clear(pinInput)
		clear(deviceInput)
		if err != nil {
			t.Fatal(err)
		}
		tr := &http.Transport{TLSClientConfig: cfg, DialContext: func(ctx context.Context, _, _ string) (net.Conn, error) {
			return (&net.Dialer{}).DialContext(ctx, "tcp", server.Listener.Addr().String())
		}}
		defer tr.CloseIdleConnections()
		client := Transport{ctx: t.Context(), http: &http.Client{Transport: tr}}
		request, err := client.Request("GET", "/api/narad/v1/workspace/watch", "", nil)
		if err != nil {
			t.Fatal(err)
		}
		var result response
		err = request.Run(&result)
		if correct && (err != nil || result.status != 200 || result.data != "data: ok\n\n") {
			t.Fatalf("%v %+v", err, result)
		}
		if !correct && err == nil {
			t.Fatal("accepted another installation")
		}
		request, _ = client.Request("GET", "/api/auth/me", "", nil)
		request.Cancel()
		if request.Run(&result) == nil {
			t.Fatal("cancellation ignored")
		}
	}
}

func TestRequestOwnsBodyAfterBindingReturns(t *testing.T) {
	client := Transport{ctx: t.Context()}
	input := []byte("payload")
	request, err := client.Request("POST", "/api/remote/claim", "application/json", input)
	if err != nil {
		t.Fatal(err)
	}
	defer request.Cancel()
	clear(input)
	got, err := io.ReadAll(request.req.Body)
	if err != nil || string(got) != "payload" {
		t.Fatal("request retained borrowed bytes")
	}
}

func TestOwnerLoginDestination(t *testing.T) {
	const base = "https://login.tailscale.com/a/"
	if !validLogin(base + "example_123-4") {
		t.Fatal("valid sign-in rejected")
	}
	for _, bad := range []string{base, base + "../admin", base + "abc?redirect=other", base + "abc#x", base + "a%2fb", "http://login.tailscale.com/a/x", "https://login.tailscale.com@other.test/a/x"} {
		if validLogin(bad) {
			t.Fatal("accepted unsafe sign-in")
		}
	}
}

func TestRestrictedRoutes(t *testing.T) {
	for _, route := range []string{"http://example.com/api/x", "//host/api/x", "/api/../private", "/api/%2E%2e/private", "/api/%252e%252e/x", "/api/internal/x", "/api/INTERNAL", "/api/abc%5Cdef", "/metrics"} {
		if validPath(route) {
			t.Errorf("unexpected path %s", route)
		}
	}
	if !validPath("/api/narad/v1/sessions?cursor=opaque%2Bvalue") {
		t.Fatal("directory rejected")
	}
}
