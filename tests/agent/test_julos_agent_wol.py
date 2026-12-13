"""Wake-on-LAN through the host agent (word wol): targets only from the root-owned permission file. Run: python3 -I -m unittest discover -s next/tests/agent"""
import os
import sys
import unittest

sys.path.insert(0, os.path.dirname(__file__))
from test_julos_agent_roles import load  # noqa: E402

FILE = "# nas\nwol nas AA:BB:CC:DD:EE:FF 192.0.2.255\nwol pc 11:22:33:44:55:66\n"


class FakeSocket:
    sent = []

    def __init__(self, *a):
        self.opts = []

    def setsockopt(self, *a):
        self.opts.append(a)

    def sendto(self, data, addr):
        FakeSocket.sent.append((data, addr, list(self.opts)))

    def close(self):
        pass


class Wol(unittest.TestCase):
    def setUp(self):
        self.a = load()
        FakeSocket.sent = []
        self.clock = [100.0]

    def send(self, body, text=FILE):
        return self.a.wol_send(body, now=lambda: self.clock[0], sock_factory=FakeSocket, text=text)

    def test_refused_without_the_word(self):
        status, body = self.send({}, text="updates\nreboot\n")
        self.assertEqual((403, {"error": "not_permitted", "need": "wol"}), (status, body))
        self.assertEqual([], FakeSocket.sent)

    def test_unknown_target_is_refused_and_nothing_is_sent(self):
        status, body = self.send({"target": "other"})
        self.assertEqual((403, "unknown_target"), (status, body["error"]))
        self.assertEqual([], FakeSocket.sent)

    def test_caller_cannot_choose_mac_or_address(self):
        for body in ({"mac": "00:00:00:00:00:00"}, {"target": "nas", "broadcast": "1.2.3.4"}, [], {"target": 5}):
            self.assertEqual(400, self.send(body)[0])
        self.assertEqual([], FakeSocket.sent)

    def test_packet_bytes_and_destination(self):
        status, body = self.send({"target": "nas"})
        self.assertEqual((200, {"sent": True, "target": "nas", "mac": "aa:bb:cc:dd:ee:ff"}), (status, body))
        data, addr, opts = FakeSocket.sent[0]
        self.assertEqual(b"\xff" * 6 + bytes.fromhex("aabbccddeeff") * 16, data)
        self.assertEqual(102, len(data))
        self.assertEqual(("192.0.2.255", 9), addr)
        self.assertIn((self.a.socket.SOL_SOCKET, self.a.socket.SO_BROADCAST, 1), opts)

    def test_empty_body_uses_the_first_target_with_default_broadcast(self):
        self.assertEqual("nas", self.send({})[1]["target"])
        self.assertEqual("255.255.255.255", self.a.parse_wol_targets("wol pc 11:22:33:44:55:66")[0][2])

    def test_rate_limit_per_target(self):
        self.assertEqual(200, self.send({"target": "nas"})[0])
        self.clock[0] += 1
        self.assertEqual((429, "rate_limited"), (lambda r: (r[0], r[1]["error"]))(self.send({"target": "nas"})))
        self.assertEqual(200, self.send({"target": "pc"})[0])
        self.clock[0] += 5
        self.assertEqual(200, self.send({"target": "nas"})[0])

    def test_config_validation(self):
        bad = "wol a aa:bb:cc:dd:ee\nwol b aa:bb:cc:dd:ee:gg\nwol c aa-bb-cc-dd-ee-ff\nwol d aa:bb:cc:dd:ee:ff 999.1.1.1\nwol e aa:bb:cc:dd:ee:ff 10.0.0.255 extra\nwol A_ b\nwol\nwol f aa:bb:cc:dd:ee:ff:00\n"
        self.assertEqual([], self.a.parse_wol_targets(bad))
        many = "".join("wol t%d aa:bb:cc:dd:ee:0%d\n" % (i, i) for i in range(7))
        self.assertEqual(4, len(self.a.parse_wol_targets(many)))
        self.assertEqual([("nas", "aa:bb:cc:dd:ee:ff", "192.0.2.255"), ("pc", "11:22:33:44:55:66", "255.255.255.255")], self.a.parse_wol_targets(FILE))

    def test_word_comes_from_wol_lines(self):
        self.assertIn("wol", self.a.parse_permissions(FILE))
        self.assertIn("wol", self.a.parse_permissions("wol\nupdates"))
        self.assertNotIn("wol", self.a.parse_permissions("updates"))

    def test_route_is_reached_through_host_api(self):
        self.a.wol_send = lambda body: (200, {"routed": body})
        self.assertEqual((200, {"routed": {}}), self.a.host_api("POST", "/v1/host/wol", {}))


if __name__ == "__main__":
    unittest.main()
