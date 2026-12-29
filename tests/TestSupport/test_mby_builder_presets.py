"""Phase 1 TDD unit tests for mby_builder.py preset helper methods."""

from __future__ import annotations

import json
from pathlib import Path
import sys
import unittest
from unittest.mock import patch

REPO_ROOT = Path(__file__).resolve().parents[2]
SDK_DIR = REPO_ROOT / "src" / "core" / "Meloberry.Application" / "AgentBridge" / "Resources"
if str(SDK_DIR) not in sys.path:
    sys.path.insert(0, str(SDK_DIR))

import mby_builder  # noqa: E402
from mby_builder import Session  # noqa: E402


class TestMbyBuilderPresets(unittest.TestCase):
    def _build_sample_session(self) -> Session:
        s = Session("Hemostasis Module", description="Primary and secondary hemostasis")
        with s.article("Primary Hemostasis", id="art_hemo") as a:
            a.text("Platelets adhere via vWF.", id="intro_text")
            a.callout("clinical", "vWD impairs platelet adhesion.", id="vwd_pearl")
        with s.quiz("Concept Check", id="quiz_hemo") as q:
            q.mcq(
                prompt="Which glycoprotein binds vWF?",
                options=[("GpIb", True), ("GpIIb/IIIa", False)],
                id="gpib_mcq",
            )
            q.flashcard("Primary plug?", "Platelets + vWF", id="plug_fc")
        return s

    def test_to_preset_dict_strips_content_and_preserves_structure(self) -> None:
        s = self._build_sample_session()
        preset_file = s.to_preset_dict(name="Hemostasis Blueprint", description="Reusable template")

        self.assertEqual(preset_file["formatVersion"], 0)
        self.assertEqual(preset_file["scope"], "workflow")
        self.assertEqual(preset_file["name"], "Hemostasis Blueprint")
        self.assertEqual(preset_file["description"], "Reusable template")

        wf = preset_file["workflowPreset"]
        self.assertEqual(wf["name"], "Hemostasis Blueprint")
        self.assertEqual(len(wf["components"]), 2)

        art_comp = wf["components"][0]
        self.assertEqual(art_comp["id"], "art_hemo")
        self.assertEqual(art_comp["kind"], "article")
        self.assertEqual(art_comp["title"], "Primary Hemostasis")
        self.assertEqual(len(art_comp["orderedItems"]), 2)
        self.assertEqual(art_comp["orderedItems"][0]["id"], "intro_text")
        self.assertEqual(art_comp["orderedItems"][0]["topic"], "text")
        self.assertEqual(art_comp["orderedItems"][0]["instanceNumber"], 1)
        self.assertNotIn("data", art_comp["orderedItems"][0])

        quiz_comp = wf["components"][1]
        self.assertEqual(quiz_comp["id"], "quiz_hemo")
        self.assertEqual(quiz_comp["kind"], "quiz")
        self.assertEqual(quiz_comp["orderedItems"][0]["topic"], "mcq")
        self.assertEqual(quiz_comp["orderedItems"][1]["topic"], "flashcard")

    def test_save_preset_pipes_json_to_mby_preset_save_stdin(self) -> None:
        s = self._build_sample_session()
        fake_stdout = json.dumps({"success": True, "data": {"id": "custom-hemo", "name": "Hemostasis Module"}})

        with patch("subprocess.run") as mock_run:
            mock_run.return_value.returncode = 0
            mock_run.return_value.stdout = fake_stdout
            mock_run.return_value.stderr = ""

            result = s.save_preset(name="Hemostasis Module", mby="mby")

        self.assertTrue(result["success"])
        args, kwargs = mock_run.call_args
        self.assertEqual(args[0], ["mby", "preset", "save", "-", "--json"])
        piped = json.loads(kwargs["input"])
        self.assertEqual(piped["scope"], "workflow")
        self.assertEqual(piped["name"], "Hemostasis Module")

    def test_apply_preset_builds_correct_cli_invocation_and_warns_in_docstring(self) -> None:
        self.assertIn("destructive", (Session.apply_preset.__doc__ or "").lower())
        fake_stdout = json.dumps({"success": True, "data": {"sessionId": "Session_20260101_000000_001"}})

        with patch("subprocess.run") as mock_run:
            mock_run.return_value.returncode = 0
            mock_run.return_value.stdout = fake_stdout
            mock_run.return_value.stderr = ""

            Session.apply_preset(
                "session-standard-study",
                session_id="Session_20260101_000000_001",
                comp="art_1",
                force=True,
                mby="mby",
            )
            args, _ = mock_run.call_args
            self.assertEqual(
                args[0],
                [
                    "mby",
                    "preset",
                    "apply",
                    "session-standard-study",
                    "Session_20260101_000000_001",
                    "--comp",
                    "art_1",
                    "--force",
                    "--json",
                ],
            )

            Session.apply_preset("./custom.mbypreset", is_file=True, force=False, mby="mby")
            args2, _ = mock_run.call_args
            self.assertEqual(
                args2[0],
                ["mby", "preset", "apply", "--file", "./custom.mbypreset", "--json"],
            )


if __name__ == "__main__":
    unittest.main()
