import sys
from pathlib import Path
sys.path.insert(0, str(Path(__file__).parent))
from mby_builder import Session

s = Session("Repro DuplicateRef & Link Lint", description="Repro test", workspace=Path(__file__).parent)

with s.article("Article One", id="art_01") as a:
    a.text("See [ATP](mby://card/atp) for details.", id="a1_text")
    a.reveal([("Cue 1", "Body 1"), ("Cue 2", "Body 2")], title="Steps 1")
    a.link("atp", "Adenosine triphosphate.", title="ATP")
    a.link("unused_card", "Never referenced.", title="Unused")

with s.article("Article Two", id="art_02") as a:
    a.text("Second article text.", id="a2_text")
    a.reveal([("Cue A", "Body A"), ("Cue B", "Body B")], title="Steps 2")

with s.quiz("Quiz One", id="quiz_01") as q:
    q.mcq("Pick A", [("A", True), ("B", False)], explanation="A is right.")

with s.quiz("Quiz Two", id="quiz_02") as q:
    q.mcq("Pick B", [("A", False), ("B", True)], explanation="B is right.")

s.write("session.json")
print("Wrote session.json cleanly with 0 SDK validation errors.")
