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
        self.created = 0
        self.mode = None            # "container:<id or name>"
        self.needs = None           # starts only while the box of this name runs
        self.stop_timeout = None
        self.ends_once = False      # ends right after its first start


class FakeDocker:
    def __init__(self):
        self.boxes, self.calls, self.away = {}, [], False
        self.denied = self.list_fails = False
        self.stops, self.clock, self.away_until, self.away_on_stop = [], [0.0], 0.0, 0.0

    def add(self, letter, name, **kw):
        self.boxes[cid(letter)] = Box(name, **kw)
        return self.boxes[cid(letter)]

    def taken(self, box):
        others = [o for o in self.boxes.values() if o is not box and o.running]
        return any(fixed and any(o.nets.get(n, (None, None))[1] == fixed or o.nets.get(n, (None, None))[0] == fixed for o in others) for n, (fixed, _) in box.nets.items())

    def inspect(self, box):
        return {"Name": "/" + box.name, "RestartCount": box.count, "HostConfig": {"AutoRemove": box.auto_remove, "NetworkMode": box.mode or "bridge"},
                "Config": {"StopTimeout": box.stop_timeout},
                "State": {"Running": box.running, "Paused": box.paused, "Restarting": box.restarting},
                "NetworkSettings": {"Networks": {n: {"NetworkID": n, "IPAMConfig": {"IPv4Address": f} if f else None} for n, (f, _) in box.nets.items()}}}

    def find(self, ref):
        return self.boxes.get(ref) or next((b for b in self.boxes.values() if b.name == ref), None)

    def call(self, method, path, timeout=30, limit=0, socket_path=None):
        if self.away:
            return None
        if self.denied:
            return "denied", b""
        if self.clock[0] < self.away_until:
            return "error", b""
        reply = lambda status, data=None: (status, json.dumps(data).encode() if data is not None else b"")
        path, _, query = path.partition("?")
        parts = path.strip("/").split("/")
        if path == "/containers/json":
            if self.list_fails:
                return reply(500, {"message": "busy"})
            return reply(200, [{"Id": i, "Names": ["/" + b.name], "Created": b.created, "HostConfig": {"NetworkMode": b.mode or "bridge"},
                                "State": "paused" if b.paused else "running" if b.running else "exited"}
                               for i, b in self.boxes.items() if b.running or query == "all=1"])
        if parts[0] == "networks":
            return reply(200, {"Containers": {i: {"IPv4Address": (b.nets[parts[1]][0] or b.nets[parts[1]][1]) + "/24"} for i, b in self.boxes.items() if b.running and parts[1] in b.nets}})
        box = self.find(parts[1])
        if box is None:
            return reply(404, {"message": "no such container"})
        if parts[2] == "json":
            return reply(200, self.inspect(box))
        self.calls.append((parts[2], box.name))
        if parts[2] == "stop":
            self.stops.append((box.name, query, timeout))
            box.running = False
            if self.away_on_stop:
                self.away_until, self.away_on_stop = self.clock[0] + self.away_on_stop, 0.0
            return reply(204)
        if box.running:
            return reply(304)
        sharer = self.find(box.mode.split(":", 1)[1]) if box.mode else None
        needed = self.find(box.needs) if box.needs else None
        if box.fails or self.taken(box) or (sharer and not sharer.running) or (needed and not needed.running):
            return reply(500, {"message": "secret docker text: address already in use"})
        box.running, box.count = True, 0
        if box.loops:
            box.restarting = True
        if box.dies or box.ends_once:
            box.running, box.ends_once = False, False
        return reply(204)


class Base(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.docker, self.helper, self.clock = FakeDocker(), [], [0.0]
        self.docker.clock = self.clock
        self.during_upgrade = None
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
        a.KEEP_BUSY_AFTER = set()
        a.PROC_DIR = os.path.join(d, "proc")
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
        if request["verb"] == "apt.upgrade" and self.during_upgrade:
            self.during_upgrade()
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
        self.assertEqual(("restarting", BOOT_A, [{"id": cid("a"), "name": "caddy"}]), (note["phase"], note["bootId"], [{"id": c["id"], "name": c["name"]} for c in note["containers"]]))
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
        note.update(phase="returning", attempts=3, held=[{"id": cid("b"), "name": "other", "at": int(time.time())}], containers=[{"id": cid("a"), "name": "caddy"}])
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


class SecondRound(Base):
    """One test per fault of the security read (audit 13, findings 1 to 7)."""

    def kernel(self, n=1):
        return self.post(n=n, body={"job": job(n), "kernel": True})

    def edit_note(self, **change):
        note = self.note()
        note.update(change)
        with open(self.agent.RESTART_FILE, "w") as f:
            json.dump(note, f)

    def outcome(self):
        got = self.status()
        return got["phase"], got["code"], got["missing"]

    def test_a_container_the_upgrade_knocked_over_is_noted_and_comes_back(self):
        box = self.docker.add("a", "caddy")
        self.during_upgrade = lambda: setattr(box, "running", False)
        self.assertEqual(200, self.kernel()[0])
        self.boot()
        self.assertTrue(box.running)
        self.assertEqual(("done", None, []), self.outcome())

    def test_what_the_upgrade_started_is_added(self):
        self.docker.add("a", "caddy")
        new = self.docker.add("b", "new", running=False)
        self.during_upgrade = lambda: setattr(new, "running", True)
        self.kernel()
        self.assertEqual(["caddy", "new"], [c["name"] for c in self.note()["containers"]])

    def test_a_failed_upgrade_is_healed_without_a_restart(self):
        box = self.docker.add("a", "caddy")
        self.during_upgrade = lambda: setattr(box, "running", False)
        self.replies["apt.upgrade"] = {"ok": False, "code": "apt_failed"}
        status, res = self.kernel()
        self.assertEqual((500, "apt_failed"), (status, res["error"]))
        self.assertEqual(["apt.upgrade"], self.verbs())
        self.assertTrue(box.running)
        self.assertEqual(("failed", "apt_failed", []), self.outcome())
        self.assertEqual([{"name": "caddy", "code": "started"}], self.status()["fixed"])

    def test_an_unreadable_list_refuses_before_the_upgrade(self):
        self.docker.add("a", "caddy")
        self.docker.list_fails = True
        status, res = self.kernel()
        self.assertEqual((409, "docker_unavailable"), (status, res["error"]))
        self.assertEqual([], self.verbs())
        self.assertGreaterEqual(self.clock[0], 60)

    def test_an_unreadable_list_after_the_upgrade_never_restarts(self):
        self.docker.add("a", "caddy")
        self.during_upgrade = lambda: setattr(self.docker, "list_fails", True)
        status, res = self.kernel()
        self.assertEqual((500, "docker_unavailable"), (status, res["error"]))
        self.assertEqual(["apt.upgrade"], self.verbs())
        self.assertGreaterEqual(self.clock[0], 180)
        self.assertEqual(("failed", "docker_unavailable"), self.outcome()[:2])

    def test_a_denied_socket_ends_done_not_checked(self):
        self.docker.denied = True
        self.order_and_boot(stop=False)
        self.assertEqual(("done", "not_checked", []), self.outcome())

    def test_too_many_containers(self):
        self.docker.add("a", "one")
        self.docker.add("b", "two")
        self.agent.RESTART_MAX_CONTAINERS = 1
        status, res = self.kernel()
        self.assertEqual((409, "too_many"), (status, res["error"]))
        self.assertEqual([], self.verbs())

    def interrupted(self, attempts):
        box = self.docker.add("a", "caddy")
        self.post()
        box.running = False
        self.edit_note(phase="returning", attempts=attempts)
        self.fresh()                  # same boot: the agent alone ended in the middle
        self.agent.restart_resume().join(10)
        return box

    def test_an_interrupted_way_back_is_taken_up_again(self):
        self.assertTrue(self.interrupted(2).running)
        self.assertEqual(("done", None, []), self.outcome())
        self.assertEqual(3, self.note()["attempts"])

    def test_at_most_three_attempts(self):
        self.assertFalse(self.interrupted(3).running)
        self.assertEqual(("partial", "interrupted", [{"name": "caddy", "code": "start_failed"}]), self.outcome())

    def test_self_update_is_refused_while_a_restart_runs(self):
        link = self.agent.Link({"server": "https://example.com", "token": "t"}, handler=self.agent.host_api, transfers=False)
        replies = []
        link.reply = lambda id, status, body: replies.append((status, body))
        self.post()
        with mock.patch.object(self.agent, "apply_update") as update:
            link.do_update(1, {})
        update.assert_not_called()
        self.assertEqual([(409, {"error": "busy"})], replies)

    def shares_network(self, sharer_first):
        x = self.docker.add("a", "vpn")
        y = self.docker.add("b", "app")
        x.created, y.created = (2, 1) if sharer_first else (1, 2)
        y.mode = "container:" + cid("a")
        self.post()
        x.running = y.running = False
        self.boot()
        self.assertEqual(("done", None, []), self.outcome())
        self.assertEqual([("start", "vpn"), ("start", "app")], self.docker.calls)

    def test_a_container_in_anothers_network_waits_when_it_is_older(self):
        self.shares_network(True)

    def test_a_container_in_anothers_network_when_it_is_newer(self):
        self.shares_network(False)

    def test_a_second_pass_starts_what_needed_another(self):
        app = self.docker.add("a", "app")
        db = self.docker.add("b", "db")
        app.created, db.created, app.needs = 1, 2, "db"
        self.post()
        app.running = db.running = False
        self.boot()
        self.assertEqual(("done", None, []), self.outcome())
        self.assertEqual([("start", "app"), ("start", "db"), ("start", "app")], self.docker.calls)

    def clash(self, prepare=lambda holder: None, n=1):
        caddy = self.docker.add("a", "caddy", nets={"web": ("192.0.2.10", None)})
        holder = self.docker.add("b", "other", running=False, nets={"web": (None, "192.0.2.10")})
        prepare(holder)
        self.assertEqual(200, self.post(n=n)[0])
        caddy.running, holder.running = False, True
        return caddy, holder

    def test_the_holder_gets_its_own_stop_time_or_a_minute(self):
        for n, (own, t) in enumerate(((None, 60), (10, 60), (240, 240))):
            self.docker.boxes, self.docker.stops = {}, []
            self.set_boot(BOOT_A)
            self.clash(lambda h: setattr(h, "stop_timeout", own), n=n + 1)
            self.boot()
            self.assertEqual([("other", "t=%d" % t, t + 30)], self.docker.stops)
            os.remove(self.agent.RESTART_FILE)
            self.fresh()

    def test_a_holder_others_live_in_is_not_moved(self):
        for n, ref in enumerate((cid("b"), "other")):
            self.docker.boxes, self.docker.calls = {}, []
            self.set_boot(BOOT_A)
            caddy, holder = self.clash(n=n + 1)
            inside = self.docker.add("c", "inside")
            inside.mode = "container:" + ref
            self.boot()
            self.assertNotIn(("stop", "other"), self.docker.calls)
            self.assertEqual([{"name": "caddy", "code": "address_shared"}], self.status()["missing"])
            os.remove(self.agent.RESTART_FILE)
            self.fresh()

    def test_docker_away_while_a_holder_is_stopped_is_waited_for(self):
        caddy, holder = self.clash()
        self.docker.away_on_stop = 500.0
        self.boot()
        self.assertTrue(holder.running)
        self.assertEqual([], self.note()["held"])
        self.assertGreaterEqual(self.clock[0], 500)

    def test_without_the_word_docker_nothing_is_started(self):
        self.docker.add("a", "caddy")
        self.docker.add("b", "up")
        self.post()
        self.docker.boxes[cid("a")].running = False
        self.rights = {"reboot"}
        self.boot()
        self.assertEqual([], self.docker.calls)
        self.assertEqual(("partial", None, [{"name": "caddy", "code": "not_permitted"}]), self.outcome())

    def test_without_the_word_docker_all_running_is_done(self):
        self.docker.add("a", "caddy")
        self.rights = {"reboot"}
        self.order_and_boot(stop=False)
        self.assertEqual(("done", None, []), self.outcome())

    def test_docker_stop_during_the_way_back_is_busy(self):
        box = self.docker.add("a", "caddy")
        self.post()
        box.running = False
        seen = []
        real = self.docker.call

        def during(method, path, *a, **k):
            if method == "POST" and path.endswith("/start"):
                seen.append(self.agent.host_api("POST", "/v1/host/docker/stop", {"job": job(30), "id": cid("a")[:12]})[1]["error"])
            return real(method, path, *a, **k)
        self.docker.call = during
        self.boot()
        self.assertEqual(["busy"], seen)

    def test_repair_leaves_alone_what_a_person_stopped_later(self):
        a, b = self.docker.add("a", "caddy"), self.docker.add("b", "stopped-later")
        self.post()
        a.running, a.fails = False, True
        self.boot()
        a.fails, b.running = False, False
        status, res = self.post(n=10, body={"job": job(10)}, path="/v1/host/restart/repair")
        self.assertEqual((200, "done"), (status, res["phase"]))
        self.assertTrue(a.running)
        self.assertFalse(b.running)

    def test_an_old_held_holder_is_dropped(self):
        holder = self.docker.add("b", "other", running=False)
        self.post()
        self.edit_note(phase="partial", held=[{"id": cid("b"), "name": "other", "at": int(time.time()) - 25 * 3600}])
        self.boot()
        self.assertFalse(holder.running)
        self.assertEqual([], self.docker.calls)

    def failed_upgrade(self, fails):
        box = self.docker.add("a", "caddy")

        def knock():
            box.running, box.fails = False, fails
        self.during_upgrade = knock
        self.replies["apt.upgrade"] = {"ok": False, "code": "apt_failed"}
        self.kernel()
        return box

    def repair(self):
        return self.post(n=20, body={"job": job(20)}, path="/v1/host/restart/repair")

    def test_repair_after_a_failed_upgrade_stays_failed(self):
        box = self.failed_upgrade(fails=True)
        self.assertEqual(("failed", "apt_failed", [{"name": "caddy", "code": "start_failed"}]), self.outcome())
        box.fails = False
        status, res = self.repair()
        self.assertEqual((200, "failed", "apt_failed", []), (status, res["phase"], res["code"], res["missing"]))
        self.assertTrue(box.running)

    def test_no_repair_after_a_failure_with_nothing_missing(self):
        self.failed_upgrade(fails=False)
        self.assertEqual(("failed", "apt_failed", []), self.outcome())
        status, res = self.repair()
        self.assertEqual((409, "not_partial"), (status, res["error"]))

    def test_docker_away_after_a_failed_upgrade_leaves_all_missing(self):
        self.docker.add("a", "caddy")
        self.during_upgrade = lambda: setattr(self.docker, "away_until", 10 ** 9)
        self.replies["apt.upgrade"] = {"ok": False, "code": "apt_failed"}
        self.kernel()
        self.assertEqual(("failed", "apt_failed", [{"name": "caddy", "code": "start_failed"}]), self.outcome())

    def killed_while_installing(self, boot):
        box = self.docker.add("a", "caddy")
        self.post()
        self.edit_note(phase="installing")
        box.running = False
        self.fresh()
        self.set_boot(boot)
        self.agent.restart_resume().join(10)
        self.assertTrue(box.running)
        self.assertEqual(("failed", "interrupted", []), self.outcome())
        self.assertEqual([{"name": "caddy", "code": "started"}], self.status()["fixed"])

    def test_killed_while_installing_same_boot(self):
        self.killed_while_installing(BOOT_A)

    def test_killed_while_installing_other_boot(self):
        self.killed_while_installing(BOOT_B)


class ThirdRound(SecondRound.__bases__[0]):
    """One test per point of the second read (N1 to N5 and the rests)."""

    kernel, edit_note, outcome, repair = SecondRound.kernel, SecondRound.edit_note, SecondRound.outcome, SecondRound.repair

    def process(self, pid, comm, *args):
        d = os.path.join(self.tmp.name, "proc", str(pid))
        os.makedirs(d, exist_ok=True)
        for name, text in (("comm", comm + "\n"), ("cmdline", "\0".join(args or (comm,)) + "\0")):
            with open(os.path.join(d, name), "w") as f:
                f.write(text)
        return d

    def end_process(self, d):
        for name in ("comm", "cmdline"):
            os.remove(os.path.join(d, name))

    def at(self, hook):
        """Calls hook(seconds) on every sleep of the agent started next."""
        def sleep(s):
            self.clock[0] += s
            hook(self.clock[0])
        self.agent.RESTART_SLEEP = sleep

    def test_the_next_order_takes_over_what_is_still_missing(self):
        box = self.docker.add("a", "caddy")

        def knock():
            box.running, box.fails = False, True
        self.during_upgrade = knock
        self.replies["apt.upgrade"] = {"ok": False, "code": "apt_failed"}
        self.kernel()
        self.during_upgrade, self.replies = None, {}
        self.assertEqual(200, self.post(n=2)[0])
        self.assertEqual(["caddy"], [c["name"] for c in self.note()["containers"]])
        self.boot()
        self.assertEqual(("partial", None, [{"name": "caddy", "code": "start_failed"}]), self.outcome())

    def test_a_refused_order_keeps_what_was_missing(self):
        box = self.docker.add("a", "caddy")
        self.post()
        box.running, box.fails = False, True
        self.boot()
        self.replies["power"] = {"ok": False, "code": "not_permitted"}
        self.post(n=2)
        self.assertEqual(("failed", "not_permitted", [{"name": "caddy", "code": "start_failed"}]), self.outcome())
        self.assertEqual(["caddy"], [c["name"] for c in self.note()["containers"]])

    def test_the_way_back_waits_for_the_package_program(self):
        box = self.docker.add("a", "caddy")
        self.post()
        self.edit_note(phase="installing")
        apt = self.process(10, "apt-get", "apt-get", "dist-upgrade", "-y")
        self.fresh()
        seen = []

        def hook(now):
            if now >= 100 and not seen:
                seen.append(list(self.docker.calls))
                box.running = False             # the package program knocks it over after the agent died
                self.end_process(apt)
        self.at(hook)
        self.agent.restart_resume().join(10)
        self.assertEqual([[]], seen)
        self.assertTrue(box.running)
        self.assertEqual(("failed", "interrupted", []), self.outcome())

    def test_which_processes_count(self):
        self.process(1, "unattended-upgr", "/usr/bin/python3", "/usr/share/unattended-upgrades/unattended-upgrade-shutdown", "--wait-for-signal")
        self.process(2, "apt-get", "apt-get", "-s", "-q", "dist-upgrade")
        self.process(3, "dpkg-query", "dpkg-query", "-W")
        self.assertFalse(self.agent.package_running())
        self.process(4, "unattended-upgr", "/usr/bin/python3", "/usr/bin/unattended-upgrade")
        self.assertTrue(self.agent.package_running())
        self.assertFalse(self.agent.package_running(os.path.join(self.tmp.name, "nothing")))

    def reboot(self):
        """Another boot id and a new agent process; the way back is not started yet."""
        with open(os.path.join(self.tmp.name, "boot_id"), "w") as f:
            f.write(BOOT_B)
        self.fresh()

    def inner(self, d, status="", cgroup=""):
        for name, text in (("status", status), ("cgroup", cgroup)):
            with open(os.path.join(d, name), "w") as f:
                f.write(text)

    def test_apt_in_a_container_does_not_count(self):
        """A container that calls apt-get at its start and needs the proxy, which is still down: the way back must not wait for it."""
        scope = "0::/system.slice/docker-%s.scope\n" % ("a" * 64)
        self.inner(self.process(10, "apt-get", "apt-get", "update"), "Name:\tapt-get\nNSpid:\t10\t7\n", "0::/../x\n")
        self.inner(self.process(11, "apt-get", "apt-get", "update"), "NSpid:\t11\n", scope)                      # started with the pids of the machine
        self.inner(self.process(12, "dpkg", "dpkg", "-i", "x"), "NSpid:\t12\n", "4:memory:/docker/%s\n" % ("b" * 64))
        self.assertFalse(self.agent.package_running())
        own = self.process(13, "apt-get", "apt-get", "dist-upgrade")
        self.inner(own, "NSpid:\t13\n", "0::/system.slice/julos-agent-helper@1.service\n")
        self.assertTrue(self.agent.package_running())
        self.inner(own, "NSpid:\t13\n", "0::/system.slice/docker.service\n")                                     # the program of docker itself is no container
        self.assertTrue(self.agent.package_running())

    def test_after_the_restart_apt_is_waited_for_five_minutes_at_most(self):
        box = self.docker.add("a", "caddy")
        self.post()
        box.running = False
        self.process(10, "unattended-upgr", "/usr/bin/python3", "/usr/bin/unattended-upgrade")
        self.reboot()
        start = self.clock[0]
        self.agent.restart_resume().join(10)
        self.assertTrue(box.running)
        self.assertEqual("done", self.outcome()[0])
        self.assertTrue(300 <= self.clock[0] - start <= 400, self.clock[0] - start)

    def test_the_word_docker_is_read_after_the_wait(self):
        box = self.docker.add("a", "caddy")
        self.post()
        box.running = False
        apt = self.process(10, "dpkg", "dpkg", "--configure", "-a")
        self.reboot()
        gone = []

        def hook(now):
            if not gone:
                gone.append(1)
                self.rights = [r for r in self.rights if r != "docker"]
                self.end_process(apt)
        self.at(hook)
        self.agent.restart_resume().join(10)
        self.assertFalse(box.running)
        self.assertEqual([{"name": "caddy", "code": "not_permitted"}], self.outcome()[2])

    def test_an_order_while_apt_runs_is_refused_and_nothing_noted(self):
        self.process(10, "dpkg", "dpkg", "--configure", "-a")
        status, res = self.kernel()
        self.assertEqual((409, "apt_locked"), (status, res["error"]))
        self.assertEqual([], self.verbs())
        self.assertFalse(os.path.exists(self.agent.RESTART_FILE))

    def not_restarted(self, fails):
        box = self.docker.add("a", "caddy")
        self.post()
        box.running, box.fails = False, fails            # the shutdown had stopped it already
        self.edit_note(time=int(time.time()) - self.agent.RESTART_WAIT_BOOT - 1)
        self.fresh()
        self.agent.restart_resume().join(10)
        return box

    def test_accepted_but_not_restarted_is_healed(self):
        self.assertTrue(self.not_restarted(False).running)
        self.assertEqual(("failed", "no_restart", []), self.outcome())
        self.assertEqual([{"name": "caddy", "code": "started"}], self.status()["fixed"])

    def test_accepted_but_not_restarted_can_be_repaired(self):
        box = self.not_restarted(True)
        self.assertEqual(("failed", "no_restart", [{"name": "caddy", "code": "start_failed"}]), self.outcome())
        box.fails = False
        status, res = self.repair()
        self.assertEqual((200, "failed", "no_restart", []), (status, res["phase"], res["code"], res["missing"]))
        self.assertTrue(box.running)

    def test_the_action_lock_is_free_during_a_long_wait_and_held_while_starting(self):
        box = self.docker.add("a", "caddy")
        self.post()
        box.running = False
        apt = self.process(10, "apt-get", "apt-get", "upgrade")
        self.edit_note(phase="installing")       # the agent died during the upgrade: the longest wait there is
        self.fresh()
        held, real = {}, self.docker.call

        def hook(now):
            held["early" if now < 300 else "late"] = self.agent.WRITE_LOCK.locked()
            if now >= 1000:
                self.end_process(apt) if os.path.exists(os.path.join(apt, "comm")) else None

        def during(method, path, *a, **k):
            if method == "POST":
                held["start"] = self.agent.WRITE_LOCK.locked()
            return real(method, path, *a, **k)
        self.agent.docker_call = during
        self.at(hook)
        first = {}

        def keep_first(now):
            hook(now)
            if now == 500:
                first["free"] = not self.agent.WRITE_LOCK.locked()
                first["order"] = self.agent.restart_busy()
        self.at(keep_first)
        self.agent.restart_resume().join(10)
        self.assertEqual((True, True, True), (held["early"], first["free"], first["order"]))
        self.assertTrue(held["start"])
        self.assertTrue(box.running)
        self.assertFalse(self.agent.WRITE_LOCK.locked())

    def test_in_a_job_the_wait_is_five_minutes(self):
        self.docker.add("a", "caddy")
        self.during_upgrade = lambda: setattr(self.docker, "away_until", 10 ** 9)
        self.replies["apt.upgrade"] = {"ok": False, "code": "apt_failed"}
        self.kernel()
        self.assertLess(self.clock[0], 2 * self.agent.JOB_WAIT)

    def link(self):
        link = self.agent.Link({"server": "https://example.com", "token": "t"}, handler=self.agent.host_api, transfers=False)
        replies = []
        link.reply = lambda id, status, body: replies.append((status, body))
        return link, replies

    def test_a_restart_is_refused_while_the_agent_updates_itself(self):
        link, _ = self.link()
        seen = []

        def updating(*a, **k):
            seen.append(self.post()[1]["error"])
            return "0.15.0", False
        with mock.patch.object(self.agent, "apply_update", updating):
            link.do_update(1, {})
        self.assertEqual(["busy"], seen)
        self.assertEqual(200, self.post(n=2)[0])

    def test_the_update_looks_again_before_it_replaces_the_file(self):
        script = os.path.join(self.tmp.name, "agent.py")
        with open(script, "w") as f:
            f.write("old")

        def download(url, sha256, dest, opener=None):
            tmp = os.path.join(dest, "new.part")
            data = b'AGENT_VERSION = "9.0.0"\nAGENT_NAME = "julos-agent"\n'
            with open(tmp, "wb") as f:
                f.write(data)
            self.agent.RETURN_LOCK.acquire()      # a repair starts during the download
            return tmp, data
        self.agent.fetch_verified = download
        self.agent.fetch_signature = lambda url, opener=None: b""          # the signature itself is test_julos_agent_signing.py
        self.agent.verify_signature = lambda data, signature, name: None
        self.agent.SCRIPT = script
        link, replies = self.link()
        link.do_update(1, {"sha256": "0" * 64, "version": "9.0.0", "path": "/agent-files/julos-agent.py"})
        self.assertEqual([(409, {"error": "busy"})], replies)
        with open(script) as f:
            self.assertEqual("old", f.read())
        self.assertFalse(self.agent.SELF_UPDATE.locked())

    def test_a_named_socket_that_is_missing_refuses(self):
        self.docker.away = True
        self.agent.ARGS.docker_socket = os.path.join(self.tmp.name, "proxy.sock")
        status, res = self.kernel()
        self.assertEqual((409, "docker_unavailable"), (status, res["error"]))
        self.assertEqual([], self.verbs())

    def test_one_that_ended_early_gets_a_second_try(self):
        box = self.docker.add("a", "app")
        self.post()
        box.running, box.ends_once = False, True
        self.boot()
        self.assertTrue(box.running)
        self.assertEqual(("done", None, []), self.outcome())
        self.assertEqual([("start", "app"), ("start", "app")], self.docker.calls)

    def test_sysinfo_names_the_boot_and_says_null_when_it_cannot_be_read(self):
        info = lambda: self.agent.collect_sysinfo(proc=os.path.join(self.tmp.name, "proc"), etc=self.tmp.name, var_run=self.tmp.name)
        self.assertEqual(BOOT_A, info()["bootId"])
        os.remove(self.agent.BOOT_ID_FILE)
        self.assertIsNone(info()["bootId"])


if __name__ == "__main__":
    unittest.main()
