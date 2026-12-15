import csv
import json
from pathlib import Path
import tempfile
import unittest

from report import item_rows, quest_rows, safe, summarize
from run import merge_quest_shards, read, run_quests
from unittest.mock import patch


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

        with (self.root / "任务待查.csv").open(encoding="utf-8-sig", newline="") as source:
            self.assertEqual([(r["任务"], r["检查结果"]) for r in csv.DictReader(source)],
                             [("100", "依赖定义未收录")])

    def test_pending_is_distinct_from_failure_and_verified_with_findings(self):
        rows = []
        for i, label in enumerate(("not exercised", "submission rejected", "SQLite accepted / submitted / replay")):
            flow = dict(Acceptance="accepted", Objective="special", Submission=label, Projection="visible",
                        Findings=["missing branch"] if i == 2 else [], Routes=[], Unlocked=[])
            rows.append(dict(Id=i + 1, Raw={"Grade": "episode"}, Definition={"MinimumLevel": 35}, Flow=flow))
        self.put("quests/inventory.json", rows)
        quest_rows(self.root, dict(Mainline=0, Episodes=3, DependencyRows=0, Submission={}))
        with (self.root / "任务待查.csv").open(encoding="utf-8-sig", newline="") as source:
            self.assertEqual([r["检查结果"] for r in csv.DictReader(source)],
                             ["未验证交付", "交付流程待查", "已提交并重放，另有待核对项"])

    def test_mixed_inputs_rejected_before_publishing(self):
        self.put("inputs.json", {"sha256": {}})
        self.put("observed-summary.json", {})
        self.put("quests/summary.json", {"PvfSha256": "v1"})
        self.put("items/summary.json", {})
        self.put("routes/route-summary.json", {"pvf_sha256": "v2"})
        with self.assertRaisesRegex(ValueError, "Mixed input versions"):
            summarize(self.root)
        self.assertFalse((self.root / "总览.md").exists())

    def test_quest_single_worker_isolated_from_inherited_shard_settings(self):
        with patch("run.execute") as execute:
            run_quests(self.root, {"DNF110_MAINLINE_AUDIT_SHARDS": "5", "DNF110_MAINLINE_AUDIT_SHARD": "4"}, 1)
        cmd, settings, log = execute.call_args.args
        self.assertNotIn("--case", cmd)
        self.assertEqual(settings["DNF110_MAINLINE_AUDIT_SHARDS"], "1")
        self.assertEqual(settings["DNF110_MAINLINE_AUDIT_SHARD"], "0")
        self.assertEqual(log.name, "quests.log")

    def test_shards_verify_build_ids_coverage_and_submission_scope(self):
        workers = self.root / "test-root"
        output = self.root / "quests"
        runner = dict(Failed=0, Build=dict(Source=dict(BuildId="original", SourceDigest="src")),
                      Results=[dict(Group="Client110MainlineAuditTests", Name="inventory and flow audit", Passed=True)])

        def shard(index, rows, **overrides):
            folder = output / f"shard-{index:02}-of-02"
            folder.mkdir(exist_ok=True)
            log = workers / f"worker-{index:02}/artifacts/test-results"
            log.mkdir(parents=True, exist_ok=True)
            self.put(log / "latest.json", runner)
            self.put(folder / "inventory.json", rows)
            self.put(folder / "maze-issues.json", [])
            summary = dict(Shard=index, Shards=2, PvfSha256="pvf", ProfileSha256="profile", Indexed=8,
                           MazeIssueCount=0, ExpectedRows=3, SelectedRows=len(rows))
            self.put(folder / "summary.json", dict(summary, **overrides))

        def item(i, grade="epic"):
            return dict(Id=i, Raw=dict(Grade=grade, Type="dungeon") if grade else None,
                        Flow=dict(Acceptance="accepted", Submission="cleared", Routes=[], Findings=[]))

        shard(0, [item(12), item(30, None)])
        for rows, options, message in [
                ([item(12)], {}, "duplicate"),
                ([item(40)], {}, "different shard"),
                ([item(22)], {"PvfSha256": "other"}, "different builds"),
                ([item(22)], {"SelectedRows": 2}, "size mismatch")]:
            shard(1, rows, **options)
            with self.assertRaisesRegex(ValueError, message):
                merge_quest_shards(output, workers, 2)
            self.assertFalse((output / "summary.json").exists())
        runner["Build"]["Source"]["BuildId"] = "other"
        shard(1, [item(22)])
        with self.assertRaisesRegex(ValueError, "different builds"):
            merge_quest_shards(output, workers, 2)
        runner["Build"]["Source"]["BuildId"] = "original"
        shard(1, [item(22, "episode")])
        merge_quest_shards(output, workers, 2)
        summary = read(output / "summary.json")
        self.assertEqual([summary[k] for k in ("Mainline", "Episodes", "DependencyRows")], [1, 1, 1])
        self.assertEqual(summary["Submission"], {"cleared": 1})
        self.assertEqual([r["Id"] for r in read(output / "inventory.json")], [12, 22, 30])

    def test_spreadsheet_values_are_literal(self):
        self.assertEqual(safe("  =x"), "'  =x")
        self.assertEqual(safe(0), 0)
        self.assertEqual(safe("常规道具"), "常规道具")


if __name__ == "__main__":
    unittest.main()
