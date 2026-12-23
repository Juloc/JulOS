"""Restart with a way back (agent 0.15.0): GET/POST /v1/host/restart, the note, and the containers coming back after the boot. Docker and the root helper are fakes, time is faked.
Run: python3 -I -m unittest discover -s tests/agent"""
import importlib.util
import json
import os
import sys
import tempfile
import time
import unittest
from unittest import mock

AGENT = os.path.join(os.path.dirname(__file__), "..", "..", "src", "JulOS", "AgentFiles", "julos-agent.py")
BOOT_A, BOOT_B = "boot-a", "boot-b"


def load():
    spec = importlib.util.spec_from_file_location("julos_agent_restart", AGENT)
    mod = importlib.util.module_from_spec(spec)
    sys.modules["julos_agent_restart"] = mod
    spec.loader.exec_module(mod)
    return mod


def cid(letter):
    return letter * 64


def job(n):
    return "%032x" % n


class Box:
    """One container of the fake docker. nets: {network: (fixed address or None, address it takes when none is fixed)}."""

    def __init__(self, name, running=True, nets=None, auto_remove=False):
        self.name, self.running, self.nets, self.auto_remove = name, running, nets or {}, auto_remove
        self.paused = self.restarting = self.fails = self.loops = self.dies = False
        self.count = 0


class FakeDocker:
    def __init__(self):
        self.boxes, self.calls, self.away = {}, [], False
        self.no_start_after_stop = 0

    def add(self, letter, name, **kw):
        self.boxes[cid(letter)] = Box(name, **kw)
        return self.boxes[cid(letter)]

    def taken(self, box):
        others = [o for o in self.boxes.values() if o is not box and o.running]
        return any(fixed and any(o.nets.get(n, (None, None))[1] == fixed or o.nets.get(n, (None, None))[0] == fixed for o in others) for n, (fixed, _) in box.nets.items())

    def inspect(self, box):
        return {"Name": "/" + box.name, "RestartCount": box.count, "HostConfig": {"AutoRemove": box.auto_remove},
                "State": {"Running": box.running, "Paused": box.paused, "Restarting": box.restarting},
                "NetworkSettings": {"Networks": {n: {"NetworkID": n, "IPAMConfig": {"IPv4Address": f} if f else None} for n, (f, _) in box.nets.items()}}}

    def call(self, method, path, timeout=30, limit=0, socket_path=None):
        if self.away:
            return None
        reply = lambda status, data=None: (status, json.dumps(data).encode() if data is not None else b"")
        path, _, query = path.partition("?")
        parts = path.strip("/").split("/")
        if path == "/containers/json":
            return reply(200, [{"Id": i, "Names": ["/" + b.name], "State": "paused" if b.paused else "running" if b.running else "exited"}
                               for i, b in self.boxes.items() if b.running or query == "all=1"])
        if parts[0] == "networks":
            return reply(200, {"Containers": {i: {"IPv4Address": (b.nets[parts[1]][0] or b.nets[parts[1]][1]) + "/24"} for i, b in self.boxes.items() if b.running and parts[1] in b.nets}})
        box = self.boxes.get(parts[1])
        if box is None:
            return reply(404, {"message": "no such container"})
        if parts[2] == "json":
            return reply(200, self.inspect(box))
        self.calls.append((parts[2], box.name))
        if parts[2] == "stop":
            box.running = False
            return reply(204)
        if box.running:
            return reply(304)
        if box.fails or self.taken(box):
            return reply(500, {"message": "secret docker text: address already in use"})
        box.running, box.count = True, 0
        if box.loops:
            box.restarting = True
        if box.dies:
            box.running = False
        return reply(204)


class Base(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.docker, self.helper, self.clock = FakeDocker(), [], [0.0]
        self.rights = {"reboot", "updates", "docker"}
        self.updates = {"count": 2, "removals": 0, "broken": [], "proxmox": False, "packages": [{"name": "linux-image-amd64"}, {"name": "bash"}]}
        self.replies = {}
        self.fresh()
        self.set_boot(BOOT_A)

    def fresh(self):
        """A new agent process over the same state folder (the fake docker stays)."""
        self.agent = a = load()
        d = self.tmp.name
        a.RESTART_FILE, a.BOOT_ID_FILE = os.path.join(d, "restart.json"), os.path.join(d, "boot_id")
        a._JOBS = a.JobStore(os.path.join(d, "jobs.json"))
        a.RUN_MODE = "host"
        a.permissions = lambda args=None: set(self.rights)
        a.docker_call = self.docker.call
        a.helper_call = self.fake_helper
        a.update_manager = lambda which=None: "apt"
        a.collect_updates = lambda: (200, dict(self.updates))
        a.is_proxmox = lambda *x, **k: False
        a.reboot_needed = lambda: True
        a.host_caps = lambda: ["sysinfo"]
        a.RESTART_CLOCK = lambda: self.clock[0]
        a.RESTART_SLEEP = lambda s: self.clock.__setitem__(0, self.clock[0] + s)

    def fake_helper(self, request, on_line=None, timeout=3600, path=None):
        self.helper.append(request)
        return self.replies.get(request["verb"], {"ok": True, "accepted": True} if request["verb"] == "power" else {"ok": True})

    def set_boot(self, value):
        with open(self.agent.BOOT_ID_FILE, "w") as f:
            f.write(value + "\n")

    def post(self, n=1, body=None, path="/v1/host/restart"):
        with mock.patch.object(self.agent, "restart_watch", lambda: None):
            return self.agent.host_api("POST", path, {"job": job(n), "kernel": False} if body is None else body)

    def status(self):
        return self.agent.host_api("GET", "/v1/host/restart", None)[1]

    def note(self):
        with open(self.agent.RESTART_FILE) as f:
            return json.load(f)

    def order_and_boot(self, stop=True):
        """Orders the restart, then the machine boots: everything is down, the agent starts anew and runs its way back to the end."""
        self.assertEqual(200, self.post()[0])
        if stop:
            for b in self.docker.boxes.values():
                b.running = False
        self.boot()

    def boot(self):
        self.fresh()
        self.set_boot(BOOT_B)
        t = self.agent.restart_resume()
        if t:
            t.join(10)
        return t

    def verbs(self):
        return [r["verb"] for r in self.helper]


class Refusals(Base):
    def refused(self, status, code, **post):
        got = self.post(**post)
        self.assertEqual((status, code), (got[0], got[1]["error"]))
        self.assertEqual([], self.verbs())

    def test_proxmox_would_remove_and_broken(self):
        for n, (change, code, blocked) in enumerate([({"proxmox": True}, "proxmox", "proxmox"), ({"removals": 1}, "would_remove", "would_remove"), ({"broken": ["x"]}, "dpkg_broken", "broken")]):
            self.fresh()
            clean_updates = dict(self.updates)
            self.updates.update(change)
            self.refused(409, code, n=n + 1)
            self.assertEqual(blocked, self.status()["blocked"])
            self.updates = clean_updates

    def test_rights_are_read_again_at_the_call(self):
        self.rights = {"updates"}
        self.refused(403, "not_permitted")
        self.rights = {"reboot"}
        self.refused(403, "not_permitted", body={"job": job(2), "kernel": True})

    def test_busy_while_a_restart_runs(self):
        self.assertEqual(200, self.post()[0])
        self.helper.clear()
        self.agent.WRITE_LOCK = self.agent.threading.Lock()         # past the two minutes after the order
        self.refused(409, "busy", n=2)

    def test_bad_bodies(self):
        for n, body in enumerate([{"kernel": False}, {"job": "x", "kernel": False}, {"job": job(50)}, {"job": job(51), "kernel": "yes"}, {"job": job(52), "kernel": False, "force": True}]):
            self.refused(400, "invalid_request", body=body)

    def test_a_desktop_role_answers_403_and_a_desktop_agent_without_role_404(self):
        self.agent.ROLE = "desktop"
        self.assertEqual(403, self.agent.agent_api("POST", "/v1/host/restart", {"job": job(1), "kernel": False})[0])
        self.agent.ROLE, self.agent.RUN_MODE = None, "desktop"
        self.assertEqual(404, self.post()[0])
        self.assertEqual([], self.verbs())


class Order(Base):
    def test_status_before_anything(self):
        got = self.status()
        self.assertEqual(("idle", True, True, None, BOOT_A, [], []), tuple(got[k] for k in ("phase", "needed", "kernelWaits", "blocked", "bootId", "fixed", "missing")))

    def test_kernel_true_upgrades_notes_and_restarts(self):
        self.docker.add("a", "caddy")
        self.docker.add("b", "once", auto_remove=True)
        self.docker.add("c", "off", running=False)
        status, res = self.post(body={"job": job(1), "kernel": True})
        self.assertEqual((200, True), (status, res["accepted"]))
        self.assertEqual(["apt.upgrade", "power"], self.verbs())
        self.assertIs(True, self.helper[0]["full"])
        note = self.note()
        self.assertEqual(("restarting", BOOT_A, [{"id": cid("a"), "name": "caddy"}]), (note["phase"], note["bootId"], note["containers"]))
        self.assertEqual(0o600, os.stat(self.agent.RESTART_FILE).st_mode & 0o777)

    def test_without_docker_the_restart_still_goes(self):
        self.docker.away = True
        self.assertEqual(200, self.post()[0])
        self.assertEqual([], self.note()["containers"])

    def test_a_failed_install_never_restarts(self):
        self.replies["apt.upgrade"] = {"ok": False, "code": "apt_failed", "output": "E: free text"}
        status, res = self.post(body={"job": job(1), "kernel": True})
        self.assertEqual((500, "apt_failed"), (status, res["error"]))
        self.assertEqual(["apt.upgrade"], self.verbs())
        self.assertEqual(("failed", "apt_failed"), (self.status()["phase"], self.status()["code"]))

    def test_a_note_that_cannot_be_written_never_restarts(self):
        os.mkdir(self.agent.RESTART_FILE + ".tmp")
        status, res = self.post(body={"job": job(1), "kernel": True})
        self.assertEqual((500, "note_failed"), (status, res["error"]))
        self.assertEqual([], self.verbs())

    def test_a_refused_power_order_clears_the_note(self):
        self.docker.add("a", "caddy")
        self.replies["power"] = {"ok": False, "code": "not_permitted"}
        self.assertEqual(403, self.post()[0])
        self.assertEqual(("failed", []), (self.note()["phase"], self.note()["containers"]))


class WayBack(Base):
    def test_the_same_boot_starts_no_way_back(self):
        self.docker.add("a", "caddy")
        self.post()
        self.docker.boxes[cid("a")].running = False
        self.fresh()
        with mock.patch.object(self.agent, "restart_watch", lambda: None), mock.patch.object(self.agent, "way_back") as back:
            self.assertIsNone(self.agent.restart_resume())
        back.assert_not_called()
        self.assertEqual([], self.docker.calls)
        self.assertEqual("restarting", self.status()["phase"])

    def test_an_old_note_of_the_same_boot_fails(self):
        self.post()
        note = self.note()
        note["time"] -= self.agent.RESTART_WAIT_BOOT + 1
        with open(self.agent.RESTART_FILE, "w") as f:
            json.dump(note, f)
        self.fresh()
        self.agent.restart_resume().join(10)
        self.assertEqual(("failed", "no_restart"), (self.status()["phase"], self.status()["code"]))

    def test_all_back_by_themselves(self):
        self.docker.add("a", "caddy")
        self.order_and_boot(stop=False)
        got = self.status()
        self.assertEqual(("done", [], [], None), (got["phase"], got["fixed"], got["missing"], got["code"]))
        self.assertIsNotNone(got["backAt"])
        self.assertEqual([], self.docker.calls)

    def test_one_is_started_and_a_paused_one_stays(self):
        self.docker.add("a", "caddy")
        paused = self.docker.add("b", "held")
        self.assertEqual(200, self.post()[0])
        self.docker.boxes[cid("a")].running = False
        paused.paused = True
        self.boot()
        got = self.status()
        self.assertEqual(("done", [{"name": "caddy", "code": "started"}], []), (got["phase"], got["fixed"], got["missing"]))
        self.assertEqual([("start", "caddy")], self.docker.calls)

    def clash(self, holder_fixed=None, holder_noted=False):
        caddy = self.docker.add("a", "caddy", nets={"web": ("192.0.2.10", None)})
        holder = self.docker.add("b", "other", running=holder_noted, nets={"web": (holder_fixed, "192.0.2.10")})
        caddy.running = True
        self.assertEqual(200, self.post()[0])
        caddy.running, holder.running = False, True
        self.boot()
        return caddy, holder

    def test_the_clash_is_healed_and_the_holder_runs_again(self):
        caddy, holder = self.clash()
        self.assertTrue(holder.running)
        self.assertEqual([("start", "caddy"), ("stop", "other"), ("start", "caddy"), ("start", "other")], self.docker.calls)
        self.assertTrue(caddy.running)
        got = self.status()
        self.assertEqual(("done", [{"name": "caddy", "code": "address"}], []), (got["phase"], got["fixed"], got["missing"]))
        self.assertEqual([], self.note()["held"])

    def test_a_holder_with_a_fixed_address_is_not_moved(self):
        caddy, holder = self.clash(holder_fixed="192.0.2.10")
        self.assertTrue(holder.running)
        self.assertNotIn(("stop", "other"), self.docker.calls)
        got = self.status()
        self.assertEqual(("partial", [{"name": "caddy", "code": "start_failed"}]), (got["phase"], got["missing"]))
        self.assertNotIn("secret", json.dumps(got))

    def test_an_auto_remove_holder_is_not_stopped(self):
        caddy = self.docker.add("a", "caddy", nets={"web": ("192.0.2.10", None)})
        self.assertEqual(200, self.post()[0])
        caddy.running = False
        self.docker.add("b", "once", auto_remove=True, nets={"web": (None, "192.0.2.10")})
        self.boot()
        self.assertNotIn(("stop", "once"), self.docker.calls)

    def test_the_wanted_one_still_fails_and_the_holder_runs_again(self):
        caddy = self.docker.add("a", "caddy", nets={"web": ("192.0.2.10", None)})
        holder = self.docker.add("b", "other", running=False, nets={"web": (None, "192.0.2.10")})
        self.assertEqual(200, self.post()[0])
        caddy.running, caddy.fails, holder.running = False, True, True
        self.boot()
        self.assertTrue(holder.running)
        self.assertEqual(("partial", [{"name": "caddy", "code": "start_failed"}]), (self.status()["phase"], self.status()["missing"]))

    def test_a_crash_between_stop_and_start_leaves_the_holder_running(self):
        caddy = self.docker.add("a", "caddy", nets={"web": ("192.0.2.10", None)})
        holder = self.docker.add("b", "other", running=False, nets={"web": (None, "192.0.2.10")})
        self.assertEqual(200, self.post()[0])
        caddy.running, holder.running = False, True
        real = self.docker.call

        def broken(method, path, *a, **k):
            if path == "/containers/%s/start" % cid("a") and not holder.running:
                raise RuntimeError("boom")
            return real(method, path, *a, **k)
        self.docker.call = broken
        self.boot()
        self.assertTrue(holder.running)
        self.assertEqual(("partial", "internal"), (self.status()["phase"], self.status()["code"]))

    def test_an_agent_that_ended_in_the_middle_starts_the_holder_and_ends_partial(self):
        holder = self.docker.add("b", "other", running=False)
        self.docker.add("a", "caddy", running=False)
        self.post()
        note = self.note()
        note.update(phase="returning", held=[{"id": cid("b"), "name": "other"}], containers=[{"id": cid("a"), "name": "caddy"}])
        with open(self.agent.RESTART_FILE, "w") as f:
            json.dump(note, f)
        self.fresh()
        self.agent.restart_resume().join(10)
        self.assertTrue(holder.running)
        self.assertEqual([("start", "other")], self.docker.calls)
        self.assertEqual(("partial", "interrupted", [{"name": "caddy", "code": "start_failed"}]), (self.status()["phase"], self.status()["code"], self.status()["missing"]))

    def test_a_container_that_is_gone(self):
        self.docker.add("a", "caddy")
        self.assertEqual(200, self.post()[0])
        del self.docker.boxes[cid("a")]
        self.boot()
        self.assertEqual(("partial", [{"name": "caddy", "code": "gone"}]), (self.status()["phase"], self.status()["missing"]))

    def test_a_loop_or_a_stop_after_the_start_is_missing(self):
        loop = self.docker.add("a", "loop")
        dies = self.docker.add("b", "dies")
        self.assertEqual(200, self.post()[0])
        loop.running = dies.running = False
        loop.loops, dies.dies = True, True
        self.boot()
        got = self.status()
        self.assertEqual(("partial", []), (got["phase"], got["fixed"]))
        self.assertEqual([("dies", "stops"), ("loop", "stops")], sorted((m["name"], m["code"]) for m in got["missing"]))

    def test_docker_away(self):
        self.docker.add("a", "caddy")
        self.assertEqual(200, self.post()[0])
        self.docker.away = True
        self.boot()
        self.assertEqual(("partial", "docker_away"), (self.status()["phase"], self.status()["code"]))
        self.assertGreaterEqual(self.clock[0], self.agent.DOCKER_WAIT)

    def test_a_note_older_than_a_day_is_dropped(self):
        self.docker.add("a", "caddy")
        self.post()
        note = self.note()
        note["time"] -= self.agent.RESTART_NOTE_MAX_AGE + 1
        with open(self.agent.RESTART_FILE, "w") as f:
            json.dump(note, f)
        self.docker.boxes[cid("a")].running = False
        self.boot()
        self.assertEqual("idle", self.status()["phase"])
        self.assertEqual([], self.docker.calls)

    def test_a_broken_or_foreign_note_is_ignored(self):
        for text in ("{", "[1]", '{"v":1,"phase":"restarting"}', '{"other":true}', "\x00", "[" * 100000):
            with open(os.path.join(self.tmp.name, "restart.json"), "w") as f:
                f.write(text)
            self.fresh()
            self.assertIsNone(self.agent.restart_resume())
            self.assertEqual("idle", self.status()["phase"])

    def test_repair_only_when_partial(self):
        self.docker.add("a", "caddy")
        self.order_and_boot(stop=False)
        got = self.post(n=7, body={"job": job(7)}, path="/v1/host/restart/repair")
        self.assertEqual((409, "not_partial"), (got[0], got[1]["error"]))

    def test_repair_brings_the_missing_one_back(self):
        box = self.docker.add("a", "caddy")
        self.assertEqual(200, self.post()[0])
        box.running, box.fails = False, True
        self.boot()
        self.assertEqual("partial", self.status()["phase"])
        box.fails = False
        self.rights = {"reboot"}
        self.assertEqual(403, self.post(body={"job": job(8)}, path="/v1/host/restart/repair")[0])
        self.rights = {"docker"}
        self.assertEqual(400, self.post(body={"job": job(9), "kernel": True}, path="/v1/host/restart/repair")[0])
        status, res = self.post(body={"job": job(10)}, path="/v1/host/restart/repair")
        self.assertEqual((200, job(10), "done", []), (status, res["job"], res["phase"], res["missing"]))
        self.assertTrue(box.running)


if __name__ == "__main__":
    unittest.main()
