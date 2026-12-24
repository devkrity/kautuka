package main

import (
	"os"
	"path/filepath"
	"runtime"
	"testing"
)

func TestManagedEnrollmentNeverReplacesPersistedIdentity(t *testing.T) {
	if runtime.GOOS == "windows" {
		t.Skip("POSIX permissions")
	}
	dir := t.TempDir()
	state := filepath.Join(dir, "tailscaled.state")
	manual := filepath.Join(dir, "auth-key")
	automatic := filepath.Join(dir, "enroll-once")
	if _, err := enrollmentKey(state, manual, automatic); err == nil {
		t.Fatal("missing enrollment accepted")
	}
	if err := os.WriteFile(automatic, []byte("tskey-auth-managed"), 0600); err != nil {
		t.Fatal(err)
	}
	if key, err := enrollmentKey(state, manual, automatic); err != nil || key != "tskey-auth-managed" {
		t.Fatal("managed enrollment unavailable")
	}
	if err := os.WriteFile(state, []byte("persisted"), 0600); err != nil {
		t.Fatal(err)
	}
	if key, err := enrollmentKey(state, manual, automatic); err != nil || key != "" {
		t.Fatal("persisted identity replaced")
	}
}

func TestRejectEnvironmentCredentialsAndAlternateControl(t *testing.T) {
	for _, name := range []string{"TS_AUTHKEY", "TS_AUTH_KEY", "TS_CONTROL_URL", "TS_CLIENT_SECRET", "TS_ID_TOKEN"} {
		t.Run(name, func(t *testing.T) {
			t.Setenv(name, "forbidden")
			if checkEnvironment() == nil {
				t.Fatal("accepted ambient configuration")
			}
		})
	}
}

func TestProvisioningKey(t *testing.T) {
	path := filepath.Join(t.TempDir(), "key")
	if key, err := readKey(path); key != "" || err != nil {
		t.Fatal("restart without enrollment file should use state")
	}
	if runtime.GOOS == "windows" {
		t.Skip("POSIX file mode checks require Linux")
	}
	for _, invalid := range []string{"", "tskey-auth-", "tskey-client-example", "tskey-auth-example\nextra"} {
		if err := os.WriteFile(path, []byte(invalid), 0600); err != nil {
			t.Fatal(err)
		}
		if _, err := readKey(path); err == nil {
			t.Fatal("invalid key accepted")
		}
	}
	if err := os.WriteFile(path, []byte("tskey-auth-example\n"), 0600); err != nil {
		t.Fatal(err)
	}
	if key, err := readKey(path); key != "tskey-auth-example" || err != nil {
		t.Fatal("valid provisioning file rejected")
	}
	if err := os.Chmod(path, 0644); err != nil {
		t.Fatal(err)
	}
	if _, err := readKey(path); err == nil {
		t.Fatal("world-readable key accepted")
	}
}
