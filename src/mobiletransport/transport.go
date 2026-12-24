// Package mobiletransport implements the private Android application transport.
// It never opens a listener or exposes a general dial API to the UI.
package mobiletransport

import (
	"bytes"
	"context"
	"crypto"
	"crypto/ecdsa"
	"crypto/tls"
	"crypto/x509"
	"errors"
	"io"
	"net"
	"net/http"
	"net/netip"
	"net/url"
	"os"
	"path"
	"path/filepath"
	"strings"
	"tailscale.com/feature/buildfeatures"
	"tailscale.com/tsnet"
	"time"
)

// Signer bridges a non-exportable Android Keystore P-256 key. The input
// is the TLS transcript digest, not a message to hash a second time.
type Signer interface {
	SignDigest(digest []byte) ([]byte, error)
}
type deviceKey struct {
	public *ecdsa.PublicKey
	key    Signer
}

func (d deviceKey) Public() crypto.PublicKey { return d.public }
func (d deviceKey) Sign(_ io.Reader, hash []byte, opts crypto.SignerOpts) ([]byte, error) {
	if opts.HashFunc() != crypto.SHA256 || len(hash) != 32 {
		return nil, errors.New("unexpected device signature algorithm")
	}
	return d.key.SignDigest(hash)
}

// Transport connects only to the installation named in a confirmed invitation.
type Transport struct {
	node *tsnet.Server
	http *http.Client
	stop context.CancelFunc
	ctx  context.Context
}

// Browser is supplied only for an explicit owner sign-in invitation.
type Browser interface {
	OpenLogin(address string) bool
}

func validLogin(raw string) bool {
	const prefix = "https://login.tailscale.com/a/"
	token, ok := strings.CutPrefix(raw, prefix)
	if !ok || len(token) == 0 || len(token) > 256 {
		return false
	}
	for _, c := range token {
		if !(c >= 'a' && c <= 'z' || c >= 'A' && c <= 'Z' || c >= '0' && c <= '9' || c == '_' || c == '-') {
			return false
		}
	}
	return true
}

func openOwnerLogin(ctx context.Context, node *tsnet.Server, browser Browser) error {
	lc, err := node.LocalClient()
	if err != nil {
		return err
	}
	tick := time.NewTicker(500 * time.Millisecond)
	defer tick.Stop()
	for {
		status, err := lc.StatusWithoutPeers(ctx)
		if err != nil {
			return err
		}
		if status.AuthURL != "" {
			if !validLogin(status.AuthURL) || !browser.OpenLogin(status.AuthURL) {
				return errors.New("cannot open owner sign-in")
			}
			return nil
		}
		select {
		case <-ctx.Done():
			return ctx.Err()
		case <-tick.C:
		}
	}
}

func NewTransport(directory, peer, oneTimeKey string, gatewayDER, deviceDER []byte, signer Signer, browser Browser) (*Transport, error) {
	if buildfeatures.HasUDPTransport || buildfeatures.HasNATTraversal || buildfeatures.HasPortMapper ||
		buildfeatures.HasLogTail || buildfeatures.HasNetLog || buildfeatures.HasOAuthKey ||
		buildfeatures.HasServe || buildfeatures.HasWebClient || buildfeatures.HasPeerAPIServer {
		return nil, errors.New("restricted tsnet build required")
	}
	if !filepath.IsAbs(directory) || len(deviceDER) == 0 {
		return nil, errors.New("missing protected identity")
	}
	if oneTimeKey != "" && (!strings.HasPrefix(oneTimeKey, "tskey-auth-") || strings.ContainsAny(oneTimeKey, " \n\r\t")) {
		return nil, errors.New("invalid enrolment key")
	}
	if browser != nil && oneTimeKey != "" {
		return nil, errors.New("ambiguous enrolment")
	}
	fresh := browser != nil || oneTimeKey != ""
	if _, e := os.Stat(filepath.Join(directory, "tailscaled.state")); (!fresh && e != nil) || (fresh && !os.IsNotExist(e)) {
		return nil, errors.New("unexpected device state")
	}
	ip, err := netip.ParseAddr(peer)
	if err != nil || !netip.MustParsePrefix("100.64.0.0/10").Contains(ip) {
		return nil, errors.New("invalid private endpoint")
	}
	cfg, err := installationTLS(gatewayDER, deviceDER, signer)
	if err != nil {
		return nil, err
	}
	node := &tsnet.Server{Dir: directory, Hostname: "kautuka-mobile", AuthKey: oneTimeKey, AdvertiseTags: []string{"tag:kautuka-mobile"}, UserLogf: func(string, ...any) {}}
	timeout := 90 * time.Second
	if browser != nil {
		timeout = 5 * time.Minute
	}
	up, cancel := context.WithTimeout(context.Background(), timeout)
	if browser != nil {
		if err := openOwnerLogin(up, node, browser); err != nil {
			cancel()
			node.Close()
			return nil, errors.New("owner sign-in unavailable")
		}
	}
	status, err := node.Up(up)
	cancel()
	if err != nil || status.Self == nil || status.Self.Tags == nil || status.Self.Tags.Len() != 1 || status.Self.Tags.At(0) != "tag:kautuka-mobile" {
		node.Close()
		return nil, errors.New("restricted mobile network unavailable")
	}
	ctx, stop := context.WithCancel(context.Background())
	tr := &http.Transport{TLSClientConfig: cfg, TLSHandshakeTimeout: 15 * time.Second, ResponseHeaderTimeout: 45 * time.Second, IdleConnTimeout: 60 * time.Second,
		DialContext: func(ctx context.Context, _, _ string) (net.Conn, error) {
			c, cancel := context.WithTimeout(ctx, 45*time.Second)
			defer cancel()
			return node.Dial(c, "tcp", net.JoinHostPort(ip.String(), "443"))
		}}
	return &Transport{node: node, ctx: ctx, stop: stop, http: &http.Client{Transport: tr, CheckRedirect: func(*http.Request, []*http.Request) error { return http.ErrUseLastResponse }}}, nil
}
func (t *Transport) Close() error { t.stop(); t.http.CloseIdleConnections(); return t.node.Close() }

func installationTLS(gatewayDER, deviceDER []byte, signer Signer) (*tls.Config, error) {
	// gomobile lends byte slices only for the duration of the call.
	cert, err := x509.ParseCertificate(bytes.Clone(gatewayDER))
	if err != nil || cert.IsCA || cert.VerifyHostname("kautuka.internal") != nil {
		return nil, errors.New("invalid installation certificate")
	}
	roots := x509.NewCertPool()
	roots.AddCert(cert)
	cfg := &tls.Config{MinVersion: tls.VersionTLS13, RootCAs: roots, ServerName: "kautuka.internal"}
	if len(deviceDER) > 0 {
		device, e := x509.ParseCertificate(bytes.Clone(deviceDER))
		if e != nil || signer == nil {
			return nil, errors.New("invalid device identity")
		}
		key, ok := device.PublicKey.(*ecdsa.PublicKey)
		if !ok || key.Curve.Params().Name != "P-256" {
			return nil, errors.New("invalid device key")
		}
		cfg.Certificates = []tls.Certificate{{Certificate: [][]byte{device.Raw}, PrivateKey: deviceKey{key, signer}}}
	}
	return cfg, nil
}
func validPath(raw string) bool {
	u, e := url.ParseRequestURI(raw)
	return e == nil && !u.IsAbs() && u.Host == "" && strings.HasPrefix(u.Path, "/api/") &&
		!strings.HasPrefix(strings.ToLower(u.Path), "/api/internal") && !strings.ContainsAny(u.Path, "\\%") && path.Clean(u.Path) == u.Path
}

type Request struct {
	req    *http.Request
	client *http.Client
	cancel context.CancelFunc
}

func (t *Transport) Request(method, route, contentType string, body []byte) (*Request, error) {
	if !validPath(route) {
		return nil, errors.New("invalid application path")
	}
	switch method {
	case "GET", "POST", "DELETE", "PATCH", "PUT":
	default:
		return nil, errors.New("unsupported method")
	}
	ctx, cancel := context.WithCancel(t.ctx)
	req, err := http.NewRequestWithContext(ctx, method, "https://kautuka.internal"+route, bytes.NewReader(bytes.Clone(body)))
	if err != nil {
		cancel()
		return nil, errors.New("invalid request")
	}
	if contentType != "" {
		req.Header.Set("Content-Type", contentType)
	}
	return &Request{req: req, client: t.http, cancel: cancel}, nil
}
func (r *Request) Cancel() { r.cancel() }

// SaveMemoryPreferences sends the three-bit version from the previously displayed
// preferences. Never allow a wildcard, additional headers or a different resource.
func (t *Transport) SaveMemoryPreferences(route, version string, body []byte) (*Request, error) {
	if !strings.HasPrefix(route, "/api/memories/agents/") || !strings.HasSuffix(route, "/preferences") ||
		strings.Count(route, "/") != 5 || strings.ContainsAny(route, "?#") ||
		len(version) != 3 || strings.Trim(version, "01") != "" {
		return nil, errors.New("invalid preference version or path")
	}
	r, err := t.Request("PUT", route, "application/json", body)
	if err != nil {
		return nil, err
	}
	r.req.Header.Set("If-Match", `"`+version+`"`)
	return r, nil
}

// UploadSource supplies at most one 32 KiB block at a time. An empty block
// means EOF. A provider error must abort before the closing multipart boundary.
type UploadSource interface {
	NextBlock() ([]byte, error)
}

type uploadReader struct {
	ctx       context.Context
	source    UploadSource
	remaining int
	block     []byte
}

func (u *uploadReader) Read(p []byte) (int, error) {
	if err := u.ctx.Err(); err != nil {
		return 0, err
	}
	if len(p) == 0 {
		return 0, nil
	}
	if len(u.block) == 0 {
		block, err := u.source.NextBlock()
		if err != nil || len(block) > 32*1024 || len(block) > u.remaining {
			return 0, errors.New("unreadable or oversized attachment")
		}
		if len(block) == 0 {
			return 0, io.EOF
		}
		u.remaining -= len(block)
		u.block = bytes.Clone(block)
	}
	n := copy(p, u.block)
	u.block = u.block[n:]
	return n, nil
}

// Upload is deliberately non-replayable. A lost response must never cause
// net/http to resubmit a partially consumed document provider stream.
func (t *Transport) Upload(route, contentType, prefix, suffix string, source UploadSource) (*Request, error) {
	asset := strings.HasPrefix(route, "/api/sessions/") && strings.HasSuffix(route, "/assets")
	if source == nil || len(prefix)+len(suffix) > 8192 || (!asset && route != "/api/skills/import") ||
		!strings.HasPrefix(contentType, "multipart/form-data; boundary=") {
		return nil, errors.New("invalid upload")
	}
	r, err := t.Request("POST", route, contentType, nil)
	if err != nil {
		return nil, err
	}
	reader := &uploadReader{ctx: r.req.Context(), source: source, remaining: (32 << 20) - len(prefix) - len(suffix)}
	r.req.Body = io.NopCloser(io.MultiReader(strings.NewReader(prefix), reader, strings.NewReader(suffix)))
	r.req.GetBody = nil
	r.req.ContentLength = -1
	return r, nil
}

type Sink interface {
	Headers(status int, contentType string)
	Chunk(data []byte) error
}

// Run blocks the caller's worker until EOF or cancellation. Each callback
// completes before the next read, including during replay.
func (r *Request) Run(s Sink) error {
	defer r.Cancel()
	response, err := r.client.Do(r.req)
	if err != nil {
		return errors.New("private connection failed")
	}
	defer response.Body.Close()
	s.Headers(response.StatusCode, response.Header.Get("Content-Type"))
	buf := make([]byte, 32*1024)
	for {
		n, e := response.Body.Read(buf)
		if n > 0 {
			if err := s.Chunk(buf[:n]); err != nil {
				return err
			}
		}
		if e == io.EOF {
			return nil
		}
		if e != nil {
			return errors.New("interrupted response")
		}
	}
}
