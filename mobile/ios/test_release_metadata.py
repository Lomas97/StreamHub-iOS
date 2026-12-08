import hashlib
import importlib.util
import plistlib
import tempfile
import unittest
import warnings
import zipfile
from pathlib import Path


spec = importlib.util.spec_from_file_location("release_metadata", Path(__file__).with_name("release-metadata.py"))
metadata = importlib.util.module_from_spec(spec)
spec.loader.exec_module(metadata)


class IpaMetadataTests(unittest.TestCase):
    def test_metadata_preserves_bundle_identity_and_artifact_digest(self):
        with tempfile.TemporaryDirectory() as folder:
            ipa = Path(folder) / "StreamHub.ipa"
            self.fixture(ipa)
            report = metadata.inspect(ipa, "friends", "2.9.0", 25, "2.8", "Novedades")
            self.assertEqual(("ios", "friends", "arm64", 25),
                             (report["platform"], report["edition"], report["architecture"], report["build"]))
            self.assertEqual(hashlib.sha256(ipa.read_bytes()).hexdigest(), report["sha256"])
            self.assertIn("Sideloadly", report["instructions"])
            with self.assertRaises(ValueError):
                metadata.inspect(ipa, "friends", "2.9.1", 25, "2.8", "Novedades")

    def test_metadata_rejects_seed_and_changed_identifier(self):
        with tempfile.TemporaryDirectory() as folder:
            ipa = Path(folder) / "StreamHub.ipa"
            for bundle_id, seed in (("app.streamhub.mobile", True), ("other.app", False)):
                self.fixture(ipa, bundle_id, seed)
                with self.assertRaises(ValueError):
                    metadata.inspect(ipa, "friends", "2.9.0", 25, "2.8", "Novedades")

    def test_metadata_rejects_local_database_sidecars_and_ambiguous_plist(self):
        with tempfile.TemporaryDirectory() as folder:
            ipa = Path(folder) / "StreamHub.ipa"
            for name in ("streamhub-perfiles.db-wal", "streamhub-perfiles.db-shm", "streamhub.sync.json"):
                with self.subTest(name=name):
                    self.fixture(ipa)
                    with zipfile.ZipFile(ipa, "a") as archive:
                        archive.writestr(metadata.APP + name, b"fixture")
                    with self.assertRaisesRegex(ValueError, "datos o credenciales"):
                        metadata.inspect(ipa, "friends", "2.9.0", 25, "2.8", "Novedades")
            self.fixture(ipa)
            with warnings.catch_warnings(), zipfile.ZipFile(ipa, "a") as archive:
                warnings.simplefilter("ignore", UserWarning)
                archive.writestr(metadata.APP + "Info.plist", b"fixture")
            with self.assertRaisesRegex(ValueError, "duplicadas"):
                metadata.inspect(ipa, "friends", "2.9.0", 25, "2.8", "Novedades")

    @staticmethod
    def fixture(ipa, bundle_id="app.streamhub.mobile", seed=False):
        with zipfile.ZipFile(ipa, "w") as archive:
            archive.writestr(metadata.APP + "Info.plist", plistlib.dumps({
                "CFBundleIdentifier": bundle_id, "CFBundleShortVersionString": "2.9.0",
                "CFBundleVersion": "25", "CFBundleExecutable": "StreamHub",
            }))
            archive.writestr(metadata.APP + "StreamHub", b"fixture")
            if seed:
                archive.writestr(metadata.APP + "streamhub-personal.seed", b"fixture")


if __name__ == "__main__":
    unittest.main()
