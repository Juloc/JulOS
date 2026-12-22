"""Half set up packages in the update list. Read with dpkg-query, which needs no root; `dpkg --audit` ends with 2 for the agent (it wants the lock file) and is not used for this.
Run: python3 -I -m unittest discover -s tests/agent"""
import importlib.util
import os
import sys
import unittest
from unittest import mock

AGENT = os.path.join(os.path.dirname(__file__), "..", "..", "src", "JulOS", "AgentFiles", "julos-agent.py")
# as dpkg-query printed it inside the agent's unit on Debian 13: a run killed in a postinst, and one killed while unpacking
AFTER_KILL = ("apt-utils\tinstall\tunpacked\tok\n" "bash\tinstall\tinstalled\tok\n" "debianutils\tinstall\ttriggers-pending\tok\n"
              "libbrotli1:amd64\tinstall\tunpacked\tok\n" "trial-slow\tinstall\thalf-configured\tok\n" "old-thing\tdeinstall\tconfig-files\tok\n")
BROKEN_AFTER_KILL = ["apt-utils", "debianutils", "libbrotli1:amd64", "trial-slow"]
MUST_REINSTALL = "bash\tinstall\tinstalled\tok\n" "perl-modules-5.40\tinstall\thalf-installed\treinstreq\n"
HEALTHY = "bash\tinstall\tinstalled\tok\n" "old-thing\tdeinstall\tconfig-files\tok\n"


def load():
    spec = importlib.util.spec_from_file_location("julos_agent_audit", AGENT)
    mod = importlib.util.module_from_spec(spec)
    sys.modules["julos_agent_audit"] = mod
    spec.loader.exec_module(mod)
    return mod


class Audit(unittest.TestCase):
    def setUp(self):
        self.agent = load()

    def read(self, listing, sim_rc=0):
        def fake(argv, timeout=30):
            if argv[:2] == ["dpkg-query", "-W"]:
                return listing
            if argv[0] == "dpkg":
                return 2, "", "dpkg: error: unable to check lock file"
            if "dist-upgrade" in argv:
                return sim_rc, "", ""
            return 0, "", ""
        with mock.patch.object(self.agent, "run_cmd", fake), mock.patch.object(self.agent, "is_proxmox", lambda *a, **k: False):
            return self.agent.collect_updates_apt()

    def found(self, listing):
        body = self.read(listing)[1]
        return body["broken"], body["brokenKnown"]

    def test_the_states_of_a_killed_run_are_listed(self):
        self.assertEqual((BROKEN_AFTER_KILL, True), self.found((0, AFTER_KILL, "")))
        self.assertEqual((["perl-modules-5.40"], True), self.found((0, MUST_REINSTALL, "")))

    def test_a_healthy_database_says_none(self):
        self.assertEqual(([], True), self.found((0, HEALTHY, "")))

    def test_anything_but_a_read_listing_is_unknown_never_nothing(self):
        for listing in (None, (1, HEALTHY, ""), (2, "", "boom"), (0, "", ""), (0, "boom\n", "")):
            self.assertEqual(([], False), self.found(listing), listing)

    def test_a_failing_simulation_with_broken_packages_is_the_way_to_repair(self):
        status, body = self.read((0, MUST_REINSTALL, ""), sim_rc=100)
        self.assertEqual((200, ["perl-modules-5.40"], True), (status, body["broken"], body["unreadable"]))


if __name__ == "__main__":
    unittest.main()
