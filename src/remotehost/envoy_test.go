package main

import (
	"fmt"
	"net"
	"os"
	"os/exec"
	"testing"
	"time"
)

// The optional fixture uses loopback only. Its only upstream
// is the ephemeral TLS endpoint created in TestDERPClientUsesAdapterEvenWithMapIP.
func throughEnvoy(t *testing.T, upstream net.Addr) string {
	t.Helper()
	if os.Getenv("KAUTUKA_TEST_ENVOY") != "1" {
		return upstream.String()
	}
	addr := upstream.(*net.TCPAddr)
	if !addr.IP.IsLoopback() {
		t.Fatal("loopback upstream required")
	}
	listener, err := net.Listen("tcp4", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	port := listener.Addr().(*net.TCPAddr).Port
	address := listener.Addr().String()
	listener.Close()
	config := fmt.Sprintf(`static_resources:
  listeners:
  - name: private_test
    address:
      socket_address: { address: 127.0.0.1, port_value: %d }
    listener_filters:
    - name: envoy.filters.listener.tls_inspector
      typed_config:
        "@type": type.googleapis.com/envoy.extensions.filters.listener.tls_inspector.v3.TlsInspector
    filter_chains:
    - filter_chain_match:
        server_names: ["derp1f.tailscale.com"]
      filters:
      - name: envoy.filters.network.tcp_proxy
        typed_config:
          "@type": type.googleapis.com/envoy.extensions.filters.network.tcp_proxy.v3.TcpProxy
          stat_prefix: relay
          cluster: local_fixture
  clusters:
  - name: local_fixture
    connect_timeout: 2s
    type: STATIC
    load_assignment:
      cluster_name: local_fixture
      endpoints:
      - lb_endpoints:
        - endpoint:
            address:
              socket_address: { address: 127.0.0.1, port_value: %d }
`, port, addr.Port)
	proxy := exec.CommandContext(t.Context(), "envoy", "--disable-hot-restart", "--concurrency", "1", "-l", "error", "--config-yaml", config)
	proxy.Stderr = os.Stderr
	if err := proxy.Start(); err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { proxy.Process.Kill(); proxy.Wait() })
	for i := 0; i < 100; i++ {
		conn, err := net.DialTimeout("tcp4", address, 50*time.Millisecond)
		if err == nil {
			conn.Close()
			return address
		}
		time.Sleep(50 * time.Millisecond)
	}
	t.Fatal("Envoy listener did not become ready")
	return ""
}
