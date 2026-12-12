import csv
import json
from pathlib import Path
import tempfile
import unittest

from report import item_rows, quest_rows, safe, summarize


class AuditConsistency(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name)
        for name in ("items", "quests", "routes"):
            (self.root / name).mkdir()

    def put(self, name, data):
        (self.root / name).write_text(json.dumps(data), encoding="utf-8")

    def test_unsafe_dual_routing_and_repeated_ids(self):
        target = self.root / "items/stackables.tsv"
        header = "id\tstatus\tprepared_routes\tpvf_action\n"
        row = "416\tdefinition-prepared\tC44/client-effect; C507/fatigue\t[add fatigue] 50\n"
        summary = dict(GiftChecks="attempted", Count=1, ByStatus={"definition-prepared": 1},
                       ByRoute={"C44/client-effect": 1, "C507/fatigue": 1})
        target.write_text(header + row, encoding="utf-8")
        self.assertEqual(item_rows(self.root, summary)[2], [416])
        target.write_text(header + row + row, encoding="utf-8")
        with self.assertRaisesRegex(ValueError, "Duplicate item"):
            item_rows(self.root, summary)

    def test_skipped_gifts_cannot_be_a_full_audit(self):
        with self.assertRaisesRegex(ValueError, "Gift scan"):
            item_rows(self.root, {"GiftChecks": "not-run"})

    def test_dependency_gap_is_exported_and_is_not_an_epic_claim(self):
        flow = dict(Acceptance="accepted", Objective="callback", Submission="SQLite accepted / submitted / replay",
                    Projection="advertised", Findings=[], Routes=[], Unlocked=[])
        self.put("quests/inventory.json", [
            dict(Id=200, Raw={"Grade": "epic"}, Definition={}, Flow=flow),
            dict(Id=100, Raw=None, Definition=None,
                 Flow=dict(flow, Findings=["missing dependency"], Submission="not run"))])
        expected = dict(Mainline=1, Episodes=0, DependencyRows=1, Submission={flow["Submission"]: 1})
        _, submitted = quest_rows(self.root, expected)
        self.assertEqual(submitted, {"SQLite accepted": 1})
        with (self.root / "主线明细.csv").open(encoding="utf-8-sig", newline="") as source:
            self.assertEqual([r["任务"] for r in csv.DictReader(source)], ["100", "200"])

    def test_mixed_inputs_rejected_before_publishing(self):
        self.put("inputs.json", {"sha256": {}})
        self.put("observed-summary.json", {})
        self.put("quests/summary.json", {"PvfSha256": "v1"})
        self.put("items/summary.json", {})
        self.put("routes/route-summary.json", {"pvf_sha256": "v2"})
        with self.assertRaisesRegex(ValueError, "Mixed input versions"):
            summarize(self.root)
        self.assertFalse((self.root / "总览.md").exists())

    def test_spreadsheet_values_are_literal(self):
        self.assertEqual(safe("  =x"), "'  =x")
        self.assertEqual(safe(0), 0)
        self.assertEqual(safe("常规道具"), "常规道具")


if __name__ == "__main__":
    unittest.main()
