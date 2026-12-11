"""Two agents per machine (decision 93): the session agent (role desktop) never answers /v1/host/* and never opens the root helper; the service (role host)
and an agent without a role (as 0.13) still do. Run: python3 -I -m unittest discover -s next/tests/agent  (base/tools/check.sh runs it)."""
import importlib.util
import os
import sys
import unittest

AGENT = os.path.join(os.path.dirname(__file__), "..", "..", "src", "JulOS", "AgentFiles", "julos-agent.py")


def load():
    spec = importlib.util.spec_from_file_location("julos_agent_under_test", AGENT)
    mod = importlib.util.module_from_spec(spec)
    sys.modules["julos_agent_under_test"] = mod
    spec.loader.exec_module(mod)
    return mod


class Roles(unittest.TestCase):
    def setUp(self):
        self.agent = load()
        self.reached = []
        self.agent.host_api = lambda method, path, body, emit=None: (self.reached.append(path) or (200, {"ok": True}))
        self.agent.api = lambda method, path, body: (200, {"desktop": path})

    def test_the_version_is_the_one_that_knows_roles(self):
        self.assertEqual("0.14.0", self.agent.AGENT_VERSION)

    def test_desktop_role_answers_403_on_every_host_path_and_never_reaches_the_host_part(self):
        self.agent.ROLE = "desktop"
        for path in ("/v1/host/sysinfo", "/v1/host/files/write", "/v1/host/updates/install?x=1", "/v1/host/reboot"):
            for method in ("GET", "POST"):
                status, body = self.agent.agent_api(method, path, {})
                self.assertEqual(403, status, path)
                self.assertEqual("not_permitted", body["error"])
                self.assertEqual("desktop", body["role"])
        self.assertEqual([], self.reached)

    def test_desktop_role_still_answers_the_desktop_api(self):
        self.agent.ROLE = "desktop"
        self.assertEqual((200, {"desktop": "/v1/windows"}), self.agent.agent_api("GET", "/v1/windows", None))

    def test_desktop_role_never_opens_the_root_helper(self):
        self.agent.ROLE = "desktop"
        opened = []
        real = self.agent.socket.socket
        self.agent.socket.socket = lambda *a, **k: opened.append(a) or real(*a, **k)
        try:
            self.assertIsNone(self.agent.helper_call({"verb": "power", "op": "reboot"}))
        finally:
            self.agent.socket.socket = real
        self.assertEqual([], opened)

    def test_without_a_role_the_agent_answers_host_requests_as_0_13_did(self):
        self.agent.ROLE = None
        self.assertEqual((200, {"ok": True}), self.agent.agent_api("GET", "/v1/host/sysinfo", None))
        self.assertEqual(["/v1/host/sysinfo"], self.reached)

    def test_desktop_role_says_only_desktop_no_rights_and_its_role_in_the_hello(self):
        self.agent.ROLE = "desktop"
        self.agent.permissions = lambda: {"reboot", "files-root"}
        self.agent.host_caps = lambda: ["sysinfo", "updates"]
        hello = self.agent.desktop_hello()
        self.assertEqual(["desktop"], hello["caps"])
        self.assertEqual([], hello["allow"])
        self.assertEqual("desktop", hello["role"])

    def test_host_role_says_its_role_and_an_agent_without_one_says_none(self):
        self.agent.permissions = lambda: set()
        self.agent.host_caps = lambda: ["sysinfo"]
        self.agent.ROLE = "host"
        self.assertEqual("host", self.agent.host_hello()["role"])
        self.agent.ROLE = None
        self.assertNotIn("role", self.agent.host_hello())
        self.assertNotIn("role", self.agent.desktop_hello())
        self.assertEqual(["desktop", "host", "sysinfo"], self.agent.desktop_hello()["caps"])

    def test_the_role_decides_the_mode(self):
        ns = lambda **k: self.agent.argparse.Namespace(**{"host": False, "desktop": False, "role": None, **k})
        self.assertEqual("host", self.agent.choose_mode(ns(role="host")))
        self.assertEqual("desktop", self.agent.choose_mode(ns(role="desktop")))
        parsed = self.agent.parse_args(["--role", "desktop"])
        self.assertEqual("desktop", parsed.role)
        with self.assertRaises(SystemExit):
            self.agent.parse_args(["--role", "root"])


if __name__ == "__main__":
    unittest.main()
