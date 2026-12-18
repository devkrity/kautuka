// Command remotehost relays a private tailnet listener to Gateway's remote TLS
// socket. Manager owns the network namespace, Envoy egress policy and mounts.
package main

import (
	"context"
	"errors"
	"log"
	"os"
	"os/signal"
	"strings"
	"syscall"
	"time"

	"tailscale.com/feature/buildfeatures"
	"tailscale.com/tsnet"
)

const (
	gatewaySocket = "/run/kautuka/gateway-remote/gateway-remote.sock"
	stateDir      = "/data/tsnet"
	keyFile       = "/run/kautuka/remotehost/auth-key"
	setupKeyFile  = "/run/kautuka/gateway-remote/enroll-once"
	serverTag     = "tag:kautuka-remotehost"
	mobileTag     = "tag:kautuka-mobile"
)

func main() {
	ctx, stop := signal.NotifyContext(context.Background(), os.Interrupt, syscall.SIGTERM)
	defer stop()
	if err := run(ctx); err != nil && ctx.Err() == nil {
		// Only fixed messages leave this component. Backend errors can include
		// interactive enrollment links, environment details or private identifiers.
		log.Fatal(err)
	}
}

func run(ctx context.Context) error {
	if buildfeatures.HasUDPTransport || buildfeatures.HasNATTraversal || buildfeatures.HasPortMapper ||
		buildfeatures.HasLogTail || buildfeatures.HasNetLog || buildfeatures.HasOAuthKey ||
		buildfeatures.HasServe || buildfeatures.HasWebClient || buildfeatures.HasPeerAPIServer || !buildfeatures.HasUseProxy {
		return errors.New("restricted tsnet build required")
	}
	if err := checkEnvironment(); err != nil {
		return err
	}
	key, err := enrollmentKey(stateDir+"/tailscaled.state", keyFile, setupKeyFile)
	if err != nil {
		return err
	}

	adapter, err := startEgressAdapter()
	if err != nil {
		return errors.New("restricted egress unavailable")
	}
	defer adapter.Close()
	node := &tsnet.Server{
		Dir:           stateDir,
		Hostname:      "kautuka",
		AuthKey:       key,
		AdvertiseTags: []string{serverTag},
		UserLogf:      func(string, ...any) {},
		Logf:          func(string, ...any) {},
	}
	up, cancel := context.WithTimeout(ctx, 90*time.Second)
	status, err := node.Up(up)
	cancel()
	defer node.Close()
	if err != nil {
		return errors.New("private network unavailable")
	}
	if status.Self == nil || status.Self.Tags == nil || status.Self.Tags.Len() != 1 || status.Self.Tags.At(0) != serverTag {
		return errors.New("unexpected RemoteHost network role")
	}
	allow, err := mobileAdmission(node)
	if err != nil {
		return err
	}
	listener, err := node.Listen("tcp", ":443")
	if err != nil {
		return errors.New("private listener unavailable")
	}
	log.Print("private listener ready")
	if err := serve(ctx, listener, gatewaySocket, allow); err != nil {
		return errors.New("private listener stopped")
	}
	return nil
}

// Gateway places only a short-lived server key in the shared, read-only
// socket directory. A restart must never replace an existing node identity.
func enrollmentKey(state, manual, automatic string) (string, error) {
	if info, err := os.Lstat(state); err == nil {
		if !info.Mode().IsRegular() || info.Size() == 0 {
			return "", errors.New("invalid RemoteHost state")
		}
		return "", nil
	} else if !errors.Is(err, os.ErrNotExist) {
		return "", errors.New("unreadable RemoteHost state")
	}
	key, err := readKey(manual)
	if err != nil || key != "" {
		return key, err
	}
	key, err = readKey(automatic)
	if err != nil {
		return "", err
	}
	if key == "" {
		return "", errors.New("missing RemoteHost enrollment")
	}
	return key, nil
}

func checkEnvironment() error {
	for _, name := range []string{"TS_AUTHKEY", "TS_AUTH_KEY", "TS_CONTROL_URL", "TS_CLIENT_SECRET", "TS_CLIENT_ID", "TS_ID_TOKEN", "TS_AUDIENCE"} {
		if os.Getenv(name) != "" {
			return errors.New("ambient Tailscale configuration is forbidden")
		}
	}
	return nil
}

func readKey(path string) (string, error) {
	info, err := os.Lstat(path)
	if errors.Is(err, os.ErrNotExist) { // Restarts use the persisted identity.
		return "", nil
	}
	if err != nil || !info.Mode().IsRegular() || info.Size() > 4096 || info.Mode().Perm()&0037 != 0 {
		return "", errors.New("invalid RemoteHost enrollment file")
	}
	data, err := os.ReadFile(path)
	if err != nil {
		return "", errors.New("unreadable RemoteHost enrollment file")
	}
	key := strings.TrimSpace(string(data))
	if !strings.HasPrefix(key, "tskey-auth-") || len(key) <= len("tskey-auth-") || strings.ContainsAny(key, " \t\r\n") {
		return "", errors.New("invalid RemoteHost enrollment key")
	}
	return key, nil
}

func mobileAdmission(node *tsnet.Server) (func(context.Context, string) bool, error) {
	local, err := node.LocalClient()
	if err != nil {
		return nil, errors.New("private network identity unavailable")
	}
	allow := func(ctx context.Context, addr string) bool {
		lookup, cancel := context.WithTimeout(ctx, connectTimeout)
		defer cancel()
		peer, err := local.WhoIs(lookup, addr)
		return err == nil && peer != nil && peer.Node != nil && len(peer.Node.Tags) == 1 && peer.Node.Tags[0] == mobileTag
	}

	return allow, nil
}
