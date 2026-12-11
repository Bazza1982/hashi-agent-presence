"""Privacy regression tests use disposable Git repositories and tiny fake media."""
from pathlib import Path
import json
import subprocess
import tempfile
import unittest

import pack_distribution as policy


class DistributionTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(prefix="hap-pack-policy-")
        self.addCleanup(self.temp.cleanup)
        self.repo = Path(self.temp.name) / "repo"
        self.repo.mkdir()
        self.git("init", "-q")
        self.git("config", "user.name", "HAP policy tests")
        self.git("config", "user.email", "hap-tests@example.invalid")
        (self.repo / ".gitignore").write_text("# keep this comment\n/tmp/\n", encoding="utf-8")
        self.make_pack("hashiko")
        self.make_pack("public-image", media_mode="image_sequence")
        self.private = self.make_pack("private-video")
        self.git("add", ".")
        self.git("commit", "-qm", "fixture")

    def git(self, *args):
        return policy.git(self.repo, *args)

    def make_pack(self, name, **extra):
        folder = self.repo / "packs" / name
        folder.mkdir(parents=True, exist_ok=True)
        (folder / "pack.json").write_text(json.dumps({
            "schema": "ap-pack/1", "id": name, "kind": "simple", "version": "1.0.0", **extra
        }), encoding="utf-8")
        (folder / "asset.bin").write_bytes(("media:" + name).encode())
        return folder

    def make_private(self):
        return policy.set_visibility(self.repo, "private-video", "private")

    def test_untrack_preserves_modified_files_and_other_index_entries(self):
        media = self.private / "asset.bin"
        media.write_bytes(b"modified uncommitted original")
        result = self.make_private()
        self.assertEqual(result["untracked_from_index"], 2)
        self.assertEqual(media.read_bytes(), b"modified uncommitted original")
        self.assertEqual(self.git("ls-files", "--", "packs/private-video"), b"")
        self.assertIn(b"packs/hashiko/pack.json", self.git("ls-files"))
        self.assertIn("# keep this comment", (self.repo / ".gitignore").read_text())
        self.assertEqual(policy.check(self.repo)["private"], ["private-video"])
        self.git("check-ignore", "--", "packs/private-video/new.mp4")
        # Re-running after its own staged deletions is harmless.
        self.assertEqual(self.make_private()["untracked_from_index"], 0)

    def test_staged_version_is_not_discarded(self):
        path = self.private / "asset.bin"
        path.write_bytes(b"staged version")
        self.git("add", str(path))
        staged = self.git("show", ":packs/private-video/asset.bin")
        with self.assertRaisesRegex(policy.PolicyError, "staged changes"):
            self.make_private()
        self.assertEqual(staged, self.git("show", ":packs/private-video/asset.bin"))
        self.assertFalse((self.private / policy.MARKER).exists())

    def test_new_untracked_private_pack_and_public_toggle(self):
        folder = self.make_pack("new-private")
        policy.set_visibility(self.repo, str(folder), "private")
        self.assertIn("new-private", policy.check(self.repo)["private"])
        policy.set_visibility(self.repo, "new-private", "public")
        self.assertFalse((folder / policy.MARKER).exists())
        self.assertIn("new-private", policy.check(self.repo)["public"])
        self.assertEqual(self.git("ls-files", "--", "packs/new-private"), b"")

    def test_force_added_private_file_is_rejected(self):
        self.make_private()
        self.git("add", "-f", "packs/private-video/asset.bin")
        with self.assertRaisesRegex(policy.PolicyError, "Git index"):
            policy.check(self.repo)
        with self.assertRaises(policy.PolicyError):
            policy.export_public(self.repo, self.repo / "tmp" / "unsafe")

    def test_marker_without_rule_fails_closed(self):
        (self.private / policy.MARKER).touch()
        with self.assertRaisesRegex(policy.PolicyError, "must agree"):
            policy.check(self.repo)

    def test_rule_survives_public_only_checkout_but_missing_marker_fails(self):
        self.make_private()
        (self.private / policy.MARKER).unlink()
        with self.assertRaisesRegex(policy.PolicyError, "must agree"):
            policy.check(self.repo)
        # A fresh public checkout contains the rule but no private directory.
        import shutil
        shutil.rmtree(self.private)
        self.assertEqual(policy.check(self.repo)["private"], [])

    def test_negated_ignore_rule_is_rejected(self):
        self.make_private()
        with (self.repo / ".gitignore").open("a") as out:
            out.write("!/packs/private-video/\n!/packs/private-video/**\n")
        with self.assertRaisesRegex(policy.PolicyError, "not effectively"):
            policy.check(self.repo)

    def test_export_excludes_private_material_and_working_backups(self):
        self.make_private()
        work = self.repo / "packs/hashiko/.originals"
        work.mkdir()
        (work / "old.bin").write_bytes(b"working backup")
        pack = work.parent
        (pack / "raw.ZIP").write_bytes(b"source archive")
        (pack / "preparation.json").write_text("{}", encoding="utf-8")
        (pack / "qa").mkdir()
        (pack / "qa" / "source.json").write_text("{}", encoding="utf-8")
        output = self.repo / "tmp/public-packs"
        result = policy.export_public(self.repo, output)
        self.assertEqual(set(result["public"]), {"hashiko", "public-image"})
        self.assertFalse((output / "private-video").exists())
        self.assertFalse(list(output.rglob(policy.MARKER)))
        for source in (".originals", "raw.ZIP", "preparation.json", "qa"):
            self.assertFalse((output / "hashiko" / source).exists())
            self.assertTrue((pack / source).exists())
        self.assertEqual((output / "hashiko/asset.bin").read_bytes(),
                         (self.repo / "packs/hashiko/asset.bin").read_bytes())
        self.assertNotIn("private-video", (output / "pack-distribution.json").read_text())
        self.assertEqual((self.private / "asset.bin").read_bytes(), b"media:private-video")

    def test_existing_output_and_source_output_are_rejected(self):
        self.make_private()
        output = self.repo / "tmp/previous"
        output.mkdir(parents=True)
        secret = output / "old-private.mp4"
        secret.write_bytes(b"must not silently publish")
        with self.assertRaisesRegex(policy.PolicyError, "new directory"):
            policy.export_public(self.repo, output)
        self.assertEqual(secret.read_bytes(), b"must not silently publish")
        with self.assertRaisesRegex(policy.PolicyError, "outside"):
            policy.export_public(self.repo, self.repo / "packs/exported")
        with self.assertRaises(policy.PolicyError):
            policy.set_visibility(self.repo, "../elsewhere", "private")

    def test_public_extension_cannot_depend_on_private_base(self):
        self.make_private()
        self.make_pack("public-extension", kind="extension", extends="private-video")
        with self.assertRaisesRegex(policy.PolicyError, "private/missing"):
            policy.export_public(self.repo, self.repo / "tmp/export")

    def test_nested_private_marker_and_duplicate_ids_are_rejected(self):
        self.make_private()
        nested = self.repo / "packs/hashiko/nested"
        nested.mkdir()
        (nested / policy.MARKER).touch()
        with self.assertRaisesRegex(policy.PolicyError, "inside public"):
            policy.export_public(self.repo, self.repo / "tmp/export")
        self.make_pack("duplicate", id="hashiko")
        with self.assertRaisesRegex(policy.PolicyError, "duplicate"):
            policy.check(self.repo)

    def test_visibility_change_during_copy_discards_output(self):
        from unittest.mock import patch
        self.make_private()
        original_copy = policy.shutil.copy2
        changed = False

        def copy_and_make_private(source, target):
            nonlocal changed
            result = original_copy(source, target)
            if not changed:
                changed = True
                policy.set_visibility(self.repo, "hashiko", "private")
            return result

        output = self.repo / "tmp/changed-during-copy"
        with patch.object(policy.shutil, "copy2", side_effect=copy_and_make_private):
            with self.assertRaisesRegex(policy.PolicyError, "changed during export"):
                policy.export_public(self.repo, output)
        self.assertFalse(output.exists())
        self.assertFalse(list(output.parent.glob(".hap-public-*")))

    def test_dry_run_writes_nothing(self):
        self.make_private()
        output = self.repo / "tmp/dry"
        plan = policy.export_public(self.repo, output, dry_run=True)
        self.assertTrue(plan["dry_run"])
        self.assertFalse(output.exists())
        self.assertNotIn("private-video", plan["public"])


if __name__ == "__main__":
    unittest.main()
