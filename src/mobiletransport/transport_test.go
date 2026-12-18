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

type blocks func() ([]byte, error)

func (b blocks) NextBlock() ([]byte, error) { return b() }

func TestMemoryPreferencePrecondition(t *testing.T) {
	tr := &Transport{ctx: context.Background()}
	path := "/api/memories/agents/helper/preferences"
	r, err := tr.SaveMemoryPreferences(path, "100", []byte("{}"))
	if err != nil || r.req.Header.Get("If-Match") != `"100"` || r.req.Method != "PUT" {
		t.Fatal("missing memory precondition", err)
	}
	r.Cancel()
	for _, v := range []string{"*", "01", "100\n", "002"} {
		if _, err := tr.SaveMemoryPreferences(path, v, nil); err == nil {
			t.Fatal("invalid version accepted")
		}
	}
	if _, err := tr.SaveMemoryPreferences("/api/settings/users", "000", nil); err == nil {
		t.Fatal("wrong route")
	}
}

func TestSkillUploadIsExactAndNonReplayable(t *testing.T) {
	tr := &Transport{ctx: context.Background()}
	source := blocks(func() ([]byte, error) { return nil, nil })
	for _, path := range []string{"/api/skills/import", "/api/skills/import?scope=system", "/api/skills/other"} {
		r, err := tr.Upload(path, "multipart/form-data; boundary=x", "header", "footer", source)
		if path == "/api/skills/import" {
			if err != nil || r.req.GetBody != nil {
				t.Fatal("expected non-replayable skill import", err)
			}
			r.Cancel()
		} else if err == nil {
			t.Fatal("unexpected upload route", path)
		}
	}
}

func TestUploadStreamsAndHonoursCancellation(t *testing.T) {
	tr := &Transport{ctx: context.Background()}
	source := blocks(func() ([]byte, error) { return []byte("data"), nil })
	makeRequest := func(source UploadSource) *Request {
		r, err := tr.Upload("/api/sessions/test/assets", "multipart/form-data; boundary=x", "header", "footer", source)
		if err != nil {
			t.Fatal(err)
		}
		t.Cleanup(r.Cancel)
		if r.req.GetBody != nil || r.req.ContentLength != -1 {
			t.Fatal("upload must not be buffered or retried")
		}
		return r
	}
	calls := 0
	r := makeRequest(blocks(func() ([]byte, error) {
		calls++
		if calls == 3 {
			return nil, nil
		}
		return source()
	}))
	if calls != 0 {
		t.Fatal("eager provider read")
	}
	b, err := io.ReadAll(r.req.Body)
	if err != nil || string(b) != "headerdatadatafooter" {
		t.Fatal("incorrect multipart content")
	}
	r = makeRequest(source)
	r.Cancel()
	if _, err := io.Copy(io.Discard, r.req.Body); err == nil {
		t.Fatal("continued cancelled upload")
	}
	for _, bad := range []blocks{
		func() ([]byte, error) { return nil, io.ErrUnexpectedEOF },
		func() ([]byte, error) { return make([]byte, 32769), nil },
	} {
		got, err := io.ReadAll(makeRequest(bad).req.Body)
		if err == nil || string(got) != "header" {
			t.Fatal("failed upload was completed")
		}
	}
	u := &uploadReader{ctx: context.Background(), source: source, remaining: 4}
	var part [2]byte
	for _, want := range []string{"da", "ta"} {
		if n, err := u.Read(part[:]); err != nil || n != 2 || string(part[:]) != want {
			t.Fatal("short read lost data")
		}
	}
	if _, err := u.Read(part[:]); err == nil || err == io.EOF {
		t.Fatal("size limit was not enforced")
	}
}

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
		if r.Method == "POST" {
			doc, _, err := r.FormFile("file")
			if err != nil {
				t.Error(err)
				w.WriteHeader(400)
				return
			}
			defer doc.Close()
			n, err := io.Copy(io.Discard, doc)
			if err != nil || n != 4<<20 || r.ContentLength != -1 {
				t.Errorf("unexpected upload size %d (declared %d), error %v", n, r.ContentLength, err)
			}
			w.WriteHeader(201)
			return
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
		if correct {
			left := 128
			data := bytes.Repeat([]byte{0x91}, 32768)
			upload, err := client.Upload("/api/sessions/one/assets", "multipart/form-data; boundary=x",
				"--x\r\nContent-Disposition: form-data; name=\"file\"; filename=\"test.bin\"\r\n\r\n", "\r\n--x--\r\n",
				blocks(func() ([]byte, error) {
					if left == 0 {
						return nil, nil
					}
					left--
					return data, nil
				}))
			if err != nil {
				t.Fatal(err)
			}
			if err := upload.Run(&result); err != nil || result.status != 201 {
				t.Fatal("streaming upload failed", err, result.status)
			}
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
