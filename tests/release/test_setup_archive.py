"""Exercise the public PowerShell entry points against an isolated Git history."""
import hashlib
import json
import os
import shutil
import subprocess
import tempfile
import unittest
from pathlib import Path
from zipfile import ZipFile


RELEASE = Path(__file__).resolve().parents[2] / "scripts/release"
MANIFEST = "setup-manifest.json"
SQL = "Database/001-Subscriptions.sql"
IIS = "Operations/Configure-SubscriptionIis.ps1"
SOURCES = {
    **{f"Database/{name}": f"scripts/subscriptions/{name}" for name in (
        "001-Subscriptions.sql", "002-Hangfire.sql", "003-SubscriptionPermissions.sql", "Initialize-Subscriptions.ps1"
    )},
    IIS: "scripts/subscriptions/Configure-SubscriptionIis.ps1",
    **{f"Database/Licenses/Hangfire/{name}": f"scripts/subscriptions/vendor/hangfire/{name}"
       for name in ("LICENSE.md", "COPYING", "COPYING.LESSER", "README.md")},
    **{f"Database/Licenses/Project/{name}": name for name in ("LICENSE", "COPYRIGHT.md")},
}


class SetupArchiveTest(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.publish = self.root / "publish"
        self.publish.mkdir()
        self.repo = self.root / "source"
        self.repo.mkdir()
        self.env = {key: value for key, value in os.environ.items() if not key.upper().startswith("GIT_")}
        self.env.update(GIT_CONFIG_NOSYSTEM="1", GIT_CONFIG_GLOBAL=os.devnull)
        self.git("init", "--quiet", "--template=")
        self.git("config", "core.autocrlf", "false")
        self.scripts = self.repo / "scripts/release"
        self.scripts.mkdir(parents=True)
        for script in ("Release.Common", "New-SubscriptionSetupArtifact", "Test-SubscriptionPublish"):
            shutil.copy(RELEASE / (script + ".ps1"), self.scripts)
        self.expected = {name: path.encode() + b"\r\n\x00\xff\n" for name, path in SOURCES.items()}
        self.expected[SQL] = "SELECT 'caf\u00e9'\r\n-- no final newline".encode()
        for name, path in SOURCES.items():
            file = self.repo / path
            file.parent.mkdir(parents=True, exist_ok=True)
            file.write_bytes(self.expected[name])
        self.commit = self.commit_files("original")
        self.archive = self.root / "setup.zip"

    def git(self, *args):
        return subprocess.check_output(["git", "-C", self.repo, *args], env=self.env, text=True).strip()

    def commit_files(self, message):
        self.git("add", ".")
        self.git("-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid",
                 "-c", "commit.gpgSign=false", "commit", "-qm", message)
        return self.git("rev-parse", "HEAD")

    def run_script(self, script, args, error=None):
        result = subprocess.run(["pwsh", "-NoProfile", "-NonInteractive", "-File", self.scripts / script, *args],
                                cwd=self.root, env=self.env, capture_output=True, text=True, errors="replace")
        output = result.stdout + result.stderr
        if error is None:
            self.assertEqual(0, result.returncode, output)
        else:
            self.assertNotEqual(0, result.returncode, output)
            self.assertIn(error, output)

    def generate(self, commit, error=None):
        self.run_script("New-SubscriptionSetupArtifact.ps1", ["-OutputPath", self.archive, "-SourceCommit", commit], error)

    def verify(self, commit, error=None):
        self.run_script("Test-SubscriptionPublish.ps1",
                        ["-PublishDirectory", self.publish, "-AdministrationArchive", self.archive, "-ExpectedSourceCommit", commit], error)

    def test_administrative_exclusions_are_relative_to_the_publish_directory(self):
        self.generate(self.commit)
        self.publish = self.root / "Operations" / "Database" / "publish"
        self.publish.mkdir(parents=True)
        (self.publish / "ordinary.txt").write_text("application content")
        self.verify(self.commit)
        for path in ("Operations/ordinary.txt", "nested/Database/ordinary.txt", "script.ps1", "nested/script.sql"):
            with self.subTest(path=path):
                file = self.publish / path
                file.parent.mkdir(parents=True, exist_ok=True)
                file.write_text("administrative content")
                self.verify(self.commit, "AdministrationInApplication")
                file.unlink()

    def test_historical_and_dirty_checkouts_rebuild_identical_bytes(self):
        self.generate(self.commit)
        self.verify(self.commit)
        original = self.archive.read_bytes()
        with ZipFile(self.archive) as archive:
            self.assertEqual(sorted([*SOURCES, MANIFEST]), archive.namelist())
            self.assertEqual(self.commit, json.loads(archive.read(MANIFEST))["sourceCommit"])
            for name, expected in self.expected.items():
                self.assertEqual(expected, archive.read(name), name)
                self.assertEqual((1980, 1, 1, 0, 0, 0), archive.getinfo(name).date_time)

        (self.repo / SOURCES[SQL]).write_bytes(b"newer SQL")
        for commit_change in (False, True):
            if commit_change:
                self.commit_files("newer payload")
            self.archive.unlink()
            self.generate(self.commit)
            self.assertEqual(original, self.archive.read_bytes())
            self.verify(self.commit)

    def test_rejects_false_provenance_and_self_consistent_altered_payloads(self):
        self.generate(self.commit)
        self.git("-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid",
                 "-c", "commit.gpgSign=false", "commit", "-qm", "same payload", "--allow-empty")
        other = self.git("rev-parse", "HEAD")
        self.verify(other, "AdministrationManifestMismatch")
        with ZipFile(self.archive) as archive:
            original = {name: archive.read(name) for name in archive.namelist()}
        for field, value in (("sourceCommit", other), ("sourceRepository", "other/repo"),
                             ("sourceCommit", self.commit + "\u00ad"), ("payload", SQL), ("payload", IIS)):
            with self.subTest(field=field, value=value):
                entries = original.copy()
                manifest = json.loads(entries[MANIFEST])
                if field == "payload":
                    entries[value] += b"modified"
                    record = next(r for r in manifest["files"] if r["path"] == value)
                    record.update(length=len(entries[value]), sha256=hashlib.sha256(entries[value]).hexdigest())
                    inventory = "".join(f"{r['path']}\0{r['length']}\0{r['sha256']}\n" for r in manifest["files"])
                    manifest["inventorySha256"] = hashlib.sha256(inventory.encode()).hexdigest()
                else:
                    manifest[field] = value
                entries[MANIFEST] = json.dumps(manifest).encode()
                with ZipFile(self.archive, "w") as archive:
                    for name, data in entries.items():
                        archive.writestr(name, data)
                self.verify(self.commit, "AdministrationBytesMismatch" if field == "payload" else "AdministrationManifestMismatch")

    def test_requires_existing_commit_and_all_blobs(self):
        self.generate(self.commit)
        for invalid in ("0" * 40, self.git("rev-parse", "HEAD:LICENSE"), "invalid"):
            error = "InvalidSourceCommit"
            self.verify(invalid, error)
            self.generate(invalid, error)
        self.archive.unlink()
        (self.repo / SOURCES[IIS]).unlink()
        missing = self.commit_files("required script absent")
        self.generate(missing, "MissingSourceBlob")
        self.assertFalse(self.archive.exists())
        self.generate(self.commit)
        self.verify(missing, "MissingSourceBlob")


if __name__ == "__main__":
    unittest.main()
