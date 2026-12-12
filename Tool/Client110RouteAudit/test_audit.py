import json
from pathlib import Path
import tempfile
import unittest

from audit import add_binary_enum, load_observations, load_requests, merge


class Client110RouteAuditTests(unittest.TestCase):
    def test_keeps_client_direction_and_transport_identity(self):
        with tempfile.TemporaryDirectory() as work:
            path = Path(work) / "packets.jsonl"
            records = [
                {"direction": "C2S", "transport": "channel", "opcode": 9, "name_en": "ChannelScript"},
                {"direction": "C2S", "transport": "game", "opcode": 9, "name_en": "RecoverStamina"},
                {"direction": "ACK", "transport": "game", "opcode": 9},
            ]
            path.write_text("".join(json.dumps(row) + "\n" for row in records), encoding="utf-8")
            requests = load_requests(path)
            path.write_text(json.dumps({"data": {"cmd_names": {"9": "ENUM_NAME", "11": "OTHER"}}}),
                            encoding="utf-8")
            self.assertEqual(2, add_binary_enum(requests, path))
            self.assertEqual("RecoverStamina", requests["game", 1, 9]["name_en"])
            self.assertEqual("ChannelScript", requests["channel", 0, 9]["name_en"])
            self.assertEqual("enum_only", requests["game", 1, 11]["verified_level"])

    def test_observations_do_not_override_current_route(self):
        observed_route, conditional, unregistered = [("game", 1, opcode) for opcode in [863, 1396, 1856]]
        rows = list(merge(
            {observed_route: {"server_status": "missing"}, unregistered: {"expects_ack": 1}},
            {observed_route: {"registered": True, "status": "observation_only"},
             conditional: {"registered": False, "partyModes": ["short", "1"]}},
            {observed_route: {"registered": True, "status": "observation_only"}},
            {observed_route: {"dispatch_count": 5, "unsupported_count": 2}},
            observations_supplied=True,
        ))
        self.assertEqual(["observation_only", "conditional_dispatcher", "no_route"],
                         [row["route_status"] for row in rows])
        self.assertEqual(["observed", "no_sample_in_input", "no_sample_in_input"],
                         [row["observation_status"] for row in rows])
        self.assertEqual("missing", rows[0]["knowledge_status"])
        self.assertEqual(2, rows[0]["unsupported_count"])
        self.assertEqual(["short", "1"], rows[1]["party_modes"])
        self.assertEqual("presence", rows[1]["raid_lobby_difference"])
        self.assertEqual(1, rows[2]["expects_ack"])

    def test_history_requires_one_row_per_wire_key(self):
        with tempfile.TemporaryDirectory() as work:
            path = Path(work) / "observed.csv"
            path.write_text("transport,packet_class,opcode,dispatch_count\nGame,1,1,3\ngame,1,1,5\n",
                            encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "Duplicate observation row"):
                load_observations(path)


if __name__ == "__main__":
    unittest.main()
