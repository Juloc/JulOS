"""Half set up packages in the update list: `dpkg --audit` ends with 1 when it finds something; only a clean end without output says that nothing is half set up.
Run: python3 -I -m unittest discover -s tests/agent"""
import importlib.util
import os
import sys
import unittest
from unittest import mock

AGENT = os.path.join(os.path.dirname(__file__), "..", "..", "src", "JulOS", "AgentFiles", "julos-agent.py")
AUDIT = """The following packages are only half configured, probably due to problems
configuring them the first time.  The configuration should be retried using
dpkg --configure <package> or the configure menu option in dselect:
 openssl              Secure Sockets Layer toolkit
"""


def load():
    spec = importlib.util.spec_from_file_location("julos_agent_audit", AGENT)
    mod = importlib.util.module_from_spec(spec)
    sys.modules["julos_agent_audit"] = mod
    spec.loader.exec_module(mod)
    return mod


class Audit(unittest.TestCase):
    def setUp(self):
        self.agent = load()

    def read(self, audit):
        def fake(argv, timeout=30):
            if argv[:2] == ["dpkg", "--audit"]:
                return audit
            return 0, "", ""
        with mock.patch.object(self.agent, "run_cmd", fake), mock.patch.object(self.agent, "is_proxmox", lambda *a, **k: False):
            body = self.agent.collect_updates_apt()[1]
        return body["broken"], body["brokenKnown"]

    def test_an_end_with_1_and_output_is_a_finding(self):
        self.assertEqual((["openssl"], True), self.read((1, AUDIT, "")))
        self.assertEqual((["openssl"], True), self.read((0, AUDIT, "")))

    def test_only_a_clean_end_says_none(self):
        self.assertEqual(([], True), self.read((0, "", "")))
        for audit in (None, (1, "", ""), (2, AUDIT, ""), (1, "boom", "")):
            self.assertEqual(([], False), self.read(audit), audit)


if __name__ == "__main__":
    unittest.main()
