import csv
import json
import tempfile
import unittest
from pathlib import Path

from observed import collect


def event(record, result, queued=0, transport="Game", run="first", outcome="DispatchCompleted"):
    fields = dict(Transport=transport, Class=1, Opcode=44, Outcome=outcome,
                  Direction="ClientToServer", Connection="private-value",
                  Detail=json.dumps(dict(Result=result, Reason="private-value", QueuedPackets=queued)))
    return json.dumps(dict(Time="2026-12-12T01:00:00Z", RunId=run, RecordId=record,
                           State=[dict(Key=k, Value=v) for k, v in fields.items()])) + "\n"


class DispatchEvidence(unittest.TestCase):
    def test_duplicates_direction_redaction_and_truncated_tail(self):
        with tempfile.TemporaryDirectory() as tmp:
            folder = Path(tmp)
            duplicate = event(5, "Accepted")
            (folder / "events.jsonl").write_text(
                duplicate + event(6, "UnsupportedOpcode", transport="Channel") +
                event(7, "Ignored", outcome="Rejected") + event(8, "Sent").replace("ClientToServer", "ServerToClient")
                + event(5, "UseRejected", queued=1, run="second") + "{", encoding="utf-8")
            (folder / "events.jsonl.1.retained").write_text(duplicate, encoding="utf-8")
            target = folder / "out.csv"
            counts = collect([folder, folder / "events.jsonl"], target)
            self.assertEqual((2, 3, 1), (counts["files"], counts["dispatch_count"], counts["malformed"]))
            self.assertEqual((2, 1, 1), (counts["zero_reply_count"], counts["unsupported_count"], counts["rejected_count"]))
            self.assertNotIn("private-value", target.read_text(encoding="utf-8"))
            with target.open(encoding="utf-8") as fp:
                rows = list(csv.DictReader(fp))
            self.assertEqual([("channel", "1"), ("game", "2")], [(r["transport"], r["dispatch_count"]) for r in rows])

    def test_explicit_empty_directory_is_not_evidence(self):
        with tempfile.TemporaryDirectory() as tmp:
            with self.assertRaises(ValueError):
                collect([tmp], Path(tmp) / "out.csv")


if __name__ == "__main__":
    unittest.main()
