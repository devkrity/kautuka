import json
from pathlib import Path
import runpy
import tempfile
import unittest

provision = runpy.run_path(str(Path(__file__).with_name("setup-mobile.py")))["provision"]


class ProvisionTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.security = self.root / "security"
        self.security.mkdir(mode=0o700)
        self.config = self.security / "mobile-enrollment.json"

    def create(self, address="100.65.3.4", secret="tskey-client-fixture"):
        provision(self.root, address, "fixture", secret)

    def test_owner_only_and_no_replacement(self):
        self.create()
        self.assertEqual(0o600, self.config.stat().st_mode & 0o777)
        self.assertEqual("100.65.3.4", json.loads(self.config.read_text())["peer"])
        with self.assertRaises(FileExistsError):
            self.create("100.65.3.5")
        self.assertEqual("100.65.3.4", json.loads(self.config.read_text())["peer"])

    def test_rejects_wrong_credentials_and_peers(self):
        with self.assertRaises(ValueError):
            self.create(secret="tskey-auth-fixture")
        for address in ("example.org", "172.16.0.1", "100.128.0.1", "::1"):
            with self.assertRaises(ValueError):
                self.create(address)
        self.assertFalse(self.config.exists())

    def test_rejects_shared_target(self):
        self.security.chmod(0o770)
        with self.assertRaises(ValueError):
            self.create()
        self.assertFalse(self.config.exists())

    def test_never_follows_existing_link(self):
        target = self.root / "elsewhere"
        self.config.symlink_to(target)
        with self.assertRaises(FileExistsError):
            self.create()
        self.assertFalse(target.exists())


if __name__ == "__main__":
    unittest.main()
