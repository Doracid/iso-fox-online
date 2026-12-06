import base64
from concurrent.futures import ThreadPoolExecutor
import http.client
import io
import json
from pathlib import Path
import struct
import tempfile
import threading
import unittest
from unittest.mock import patch
import zlib

from PIL import Image

import chat_form
import combat_trace
from drawn_animation import ArtError
import fox_sheet
import server
import td_card_form as td


def unpack(test, png):
    with Image.open(io.BytesIO(png)) as image:
        test.assertEqual(image.size, (312, 260))
        test.assertEqual(image.format, "PNG")
        test.assertEqual(image.convert("RGBA").getchannel("A").getextrema(), (0, 255))
    test.assertLessEqual(len(png), 384 * 1024)
    offset, profiles = 8, []
    while offset < len(png):
        size, kind = struct.unpack_from(">I4s", png, offset)
        data = png[offset + 8:offset + 8 + size]
        crc, = struct.unpack_from(">I", png, offset + 8 + size)
        test.assertEqual(crc, zlib.crc32(kind + data))
        if kind == b"fcMb":
            profiles.append(json.loads(data))
        offset += 12 + size
    test.assertEqual(offset, len(png))
    test.assertEqual(len(profiles), 1)
    return profiles[0]


class TdCardTests(unittest.TestCase):
    def test_complete_v5_round_trip_both_ultimate_types(self):
        for description, kind in (("雪鹰", "instant"), ("雪鹰持续强化", "duration")):
            with self.subTest(kind=kind), tempfile.TemporaryDirectory() as directory:
                folder = Path(directory)
                png = td.generate_td_card_demo(description, trace_dir=folder)
                self.assertEqual(png, (folder / "td-card.png").read_bytes())
                self.assertEqual(png, td.generate_td_card_demo(description))
                trace = json.loads((folder / "trace.json").read_text("utf-8"))
                self.assertEqual(trace["td_result"]["animation_mode"], "drawn-fox-sheet")
                p = unpack(self, png)
                self.assertEqual(p["version"], 5)
                self.assertEqual(p["melee"], {"enabled": False})
                self.assertEqual(p["ranged"], {"enabled": False})
                self.assertIn(p["role"], td.ROLES)
                self.assertIn(p["style"], td.STYLES)
                c = p["tdCard"]
                self.assertEqual(set(c), set("name theme cost skillPoints unitCount unitRadius attackRange "
                                             "aggroRange deploySeconds targetRule basicAttack ultimate passives".split()))
                self.assertGreaterEqual(c["aggroRange"], max(4.5, c["attackRange"]))
                self.assertEqual(c["cost"], td.td_cost(c["skillPoints"]))
                self.assertEqual(td.evaluate_td_card_budget(p)["skillPoints"], c["skillPoints"])
                u = c["ultimate"]
                self.assertEqual(u["ultimateType"], kind)
                self.assertEqual(set(u), set("name description spRecovery spInitial spCost spPerSecond spPerAttack "
                                             "spPerHit ultimateType duration damageMultiplier attackSpeedMultiplier "
                                             "rangeBonus moveMultiplier extraTargets instantAttack durationEffects".split()))
                attacks = [c["basicAttack"]]
                if kind == "instant":
                    attacks.append(u["instantAttack"])
                    self.assertNotEqual(attacks[0]["sheet"], attacks[1]["sheet"])
                else:
                    self.assertEqual(u["instantAttack"], {"enabled": False})
                    self.assertGreater(u["damageMultiplier"], 1)
                for attack in attacks:
                    self.assertEqual(set(attack), set(td.ATTACK) | {"sheet", "anchors"})
                    self.assertIs(attack["enabled"], True)
                    self.assertEqual(len(attack["anchors"]), 5)
                    for point in attack["anchors"]:
                        self.assertTrue(all(0 <= point[k] <= 1 for k in ("x", "y")))
                    with Image.open(io.BytesIO(base64.b64decode(attack["sheet"], validate=True))) as img:
                        self.assertEqual(img.size, fox_sheet.SIZE)
                        alpha = img.convert("RGBA").getchannel("A")
                        for row in range(5):
                            self.assertIsNotNone(alpha.crop((260, row * 52, 312, row * 52 + 52)).getbbox())

    def test_sp_modes_and_invariant_corrections(self):
        for recovery, active_rate in td.SP_RATE.items():
            for kind in ("instant", "duration"):
                with self.subTest(recovery=recovery, kind=kind):
                    raw = td._demo_blueprint("铁卫")
                    c = raw["tdCard"]
                    c.update(unitCount=9, unitRadius=.1, deploySeconds=3, aggroRange=1)
                    c["basicAttack"].update(enabled=False, distance=8, isRanged=True)
                    c["ultimate"].update(ultimateType=kind, spRecovery=recovery, spInitial=100, spCost=-1,
                                         spPerSecond=-1, spPerHit=-1, spPerAttack=-1, duration=.1,
                                         damageMultiplier=1., extraTargets=0)
                    p = td.compile_blueprint(raw, "铁卫", {"free_mode": True})[0]["tdCard"]
                    self.assertEqual((p["unitCount"], p["unitRadius"], p["deploySeconds"]), (6, .35, 2.))
                    self.assertTrue(p["basicAttack"]["enabled"])
                    self.assertEqual((p["attackRange"], p["aggroRange"]), (8., 8.))
                    u = p["ultimate"]
                    self.assertEqual(u["spCost"], 8 if recovery == "auto" else 2)
                    self.assertTrue(0 <= u["spInitial"] < u["spCost"])
                    self.assertEqual([u[k] for k in td.SP_RATE.values()], [int(k == active_rate) for k in td.SP_RATE.values()])
                    if kind == "duration":
                        self.assertEqual(u["duration"], 2)
                        self.assertGreater(u["damageMultiplier"], 1)
        raw = td._demo_blueprint("铁卫持续")
        raw["tdCard"]["ultimate"]["duration"] = 40
        for free, expected in ((True, 40.), (False, 15.)):
            u = td.compile_blueprint(raw, "铁卫持续", {"free_mode": free})[0]["tdCard"]["ultimate"]
            self.assertEqual(u["duration"], expected)

    def test_price_curve_group_and_tuning(self):
        points = (0, 1, 25, 100, 120, 200, 400, 1000, 2000, 10**7)
        costs = [td.td_cost(x) for x in points]
        self.assertEqual(costs, sorted(costs))
        self.assertEqual((costs[0], costs[-1], td.td_cost(200)), (1, 10, 4))
        for x, cost in zip(points, costs):
            self.assertEqual(cost, min(10, max(1, round(1 + 3*(max(x, 1)/200)**.65))))
        p = td.compile_blueprint(td._demo_blueprint("岩卫"), "岩卫")[0]
        single = td.evaluate_td_card_budget(p)
        p["tdCard"]["unitCount"] = 4
        group = td.evaluate_td_card_budget(p)
        self.assertAlmostEqual(group["skillPoints"], single["skillPoints"] * 3.34, delta=.34)
        self.assertGreater(td.evaluate_td_card_budget(p, balance_tuning="0=2;7=2")["skillPoints"], group["skillPoints"])

    def test_td_melee_coverage_and_group_factors(self):
        payload = td.compile_blueprint(td._demo_blueprint("岩卫"), "岩卫", {"free_mode": True})[0]
        card = payload["tdCard"]
        for count in range(1, 7):
            card["unitCount"] = count
            self.assertAlmostEqual(td.evaluate_td_card_budget(payload)["groupMultiplier"], 1 + .78 * (count - 1))
        for ranged, shape, angle, factor in ((False, "sector", 99, 1), (False, "sector", 100, 1.06),
                                             (False, "thrust", 120, 1), (False, "circle", 120, 1.12), (True, "circle", 120, 1)):
            card["basicAttack"].update(isRanged=ranged, shape=shape, angle=angle)
            card["ultimate"]["instantAttack"].update(isRanged=ranged, shape=shape, angle=angle)
            weighted = td.evaluate_td_card_budget(payload)
            with patch.object(td, "_melee_coverage", return_value=1.):
                plain = td.evaluate_td_card_budget(payload)
            for key in ("basicAttack", "ultimate"):
                self.assertAlmostEqual(weighted[key], plain[key] * factor)
            self.assertEqual(weighted["base"], plain["base"])

    def test_blueprint_sets_seven_four_cost_role_benchmarks(self):
        prompt = td.td_blueprint_prompt("岩卫", {})
        self.assertIn("以4费为基准", prompt)
        for role, clue in zip(td.ROLES, ("先锋低费快移", "近卫均衡近战", "狙击高单点", "术师范围",
                                       "重装高费慢速", "医疗治疗护盾", "特种以控制")):
            self.assertIn(role, prompt)
            self.assertIn(clue, prompt)

    def test_instant_budget_normalizes_one_cast_and_scales_with_sp_frequency(self):
        p = td.compile_blueprint(td._demo_blueprint("溪谷守卫"), "溪谷守卫", {"free_mode": True})[0]
        u = p["tdCard"]["ultimate"]
        attack = u["instantAttack"]
        attack.update(cooldown=1., windup=.1, active=.2, recovery=2.)
        expected = td.evaluate_td_card_budget(p)
        self.assertGreater(expected["ultimate"], 0)
        for cooldown in (.01, 8., 90.):
            attack["cooldown"] = cooldown
            with self.subTest(cooldown=cooldown):
                self.assertEqual(td.evaluate_td_card_budget(p), expected)
                self.assertEqual(attack["cooldown"], cooldown)
        u["spCost"] *= 2
        self.assertAlmostEqual(td.evaluate_td_card_budget(p)["ultimate"], expected["ultimate"] / 2)

    def test_simulation_dps_fixture_is_a_current_three_elixir_generated_card(self):
        png = td.generate_td_card_demo("溪谷守卫，攻击回复", room_rules={"free_mode": False})
        fixture = Path(__file__).parent / "combat_sim/Fixtures/three-elixir-guard.png"
        live = unpack(self, png)["tdCard"]
        stored = unpack(self, fixture.read_bytes())["tdCard"]
        self.assertEqual(live["cost"], 3)
        for card in (live, stored):
            # The balance fixture compares combat values independently of PNG compression.
            for attack in (card["basicAttack"], card["ultimate"]["instantAttack"]):
                attack.pop("sheet")
        self.assertEqual(live, stored)

    def test_free_auto_sp_preserves_explicit_values_and_float32_readiness(self):
        description = "星鹰，初始技力49.9999，技力消耗50"
        u = td.compile_blueprint(td._demo_blueprint(description), description, {"free_mode": True})[0]["tdCard"]["ultimate"]
        self.assertEqual((u["spInitial"], u["spCost"]), (49.9999, 50))
        raw = td._demo_blueprint("铁卫")
        raw["tdCard"]["ultimate"].update(spInitial=8-1e-9, spCost=8)
        u = td.compile_blueprint(raw, "铁卫")[0]["tdCard"]["ultimate"]
        self.assertLess(struct.unpack("f", struct.pack("f", u["spInitial"]))[0], u["spCost"])

    def test_free_literals_and_competitive_fit_in_published_payload(self):
        desc = "1000血500攻的巨鹰"
        p = unpack(self, td.generate_td_card_demo(desc, room_rules={"free_mode": True}))
        c = p["tdCard"]
        self.assertEqual((p["health"], c["basicAttack"]["damage"], c["cost"]), (1000, 500, 10))
        raw = td._demo_blueprint(desc)
        raw["tdCard"]["basicAttack"]["damage"] = 10
        with self.assertRaisesRegex(ArtError, "damage=500"):
            td.compile_blueprint(raw, desc, {"free_mode": True})
        for limit in (50, 120, 200):
            p = td.compile_blueprint(raw, desc, {"skill_point_limit": limit}, first_attempt=False)[0]
            ev = td.evaluate_td_card_budget(p, limit)
            self.assertLessEqual(ev["skillPoints"], limit)
            self.assertEqual(p["tdCard"]["cost"], ev["cost"])
            self.assertEqual(p["tdCard"]["skillPoints"], ev["skillPoints"])

    def test_effects_match_runtime_wire_fields_and_supported_ports(self):
        self.assertEqual(len(td.TD_EFFECT_TO_ID), 30)
        raw = td._demo_blueprint("医师持续")
        c = raw["tdCard"]
        c.update(targetRule="ally_support", passives=[
            {"kind": "self_shield", "trigger": "lowSelfHp", "strength": 28, "duration": 2,
             "triggerCooldown": 9, "triggerParam": .4}])
        c["basicAttack"].update(isRanged=True, damage=0, effects=[
            {"kind": "ally_shield", "trigger": "ally", "duration": 3, "strength": 25}])
        c["ultimate"].update(durationEffects=[{"kind": "burn", "trigger": "everyN", "duration": 2,
                                                "interval": .5, "damage": 5, "triggerCount": 3}])
        p = td.compile_blueprint(raw, "医师持续", {"free_mode": True})[0]["tdCard"]
        for e in p["passives"] + p["basicAttack"]["effects"] + p["ultimate"]["durationEffects"]:
            self.assertEqual(set(e), set(td.MECHANIC_FIELDS) | {"kind", "trigger", "target"})
        shield = p["basicAttack"]["effects"][0]
        self.assertEqual((shield["kind"], shield["target"], shield["trigger"]), ("shield", "ally", "hit"))
        self.assertEqual(p["ultimate"]["durationEffects"][0]["triggerCount"], 3)
        self.assertEqual(p["passives"][0]["triggerCooldown"], 9)
        for unsupported_kind in ("made_up", "chill"):
            with self.subTest(unsupported_kind=unsupported_kind):
                c["passives"][0]["kind"] = unsupported_kind
                with self.assertRaisesRegex(ArtError, "未知的效果"):
                    td.compile_blueprint(raw, "医师持续")

    def test_all_thirty_effects_compile_and_can_be_priced(self):
        by_trigger = {
            "release": "blast self_blink self_shield cleanse ground pulse moving wave trap pull heal haste power "
                       "quick recall bloodpact whiffbacklash vulnerable friendlyfire",
            "hit": "poison burn slow target_blink swap root mark cripple bomb drain",
            "ally": "ally_shield",
        }
        self.assertEqual(set(td.TD_EFFECT_TO_ID), {k for kinds in by_trigger.values() for k in kinds.split()})
        for trigger, kinds in by_trigger.items():
            for kind in kinds.split():
                with self.subTest(kind=kind):
                    raw = td._demo_blueprint("星鹰")
                    effect = {"kind": kind, "trigger": trigger, "damage": 3, "strength": .2, "duration": 2,
                              "interval": .5, "healAmount": 8, "radius": 2}
                    if kind == "swap":
                        effect["target"] = "hit"
                    raw["tdCard"]["basicAttack"].update(isRanged=True, effects=[effect])
                    p = td.compile_blueprint(raw, "星鹰", {"free_mode": True})[0]
                    self.assertEqual(len(p["tdCard"]["basicAttack"]["effects"]), 1)
                    self.assertEqual(td.evaluate_td_card_budget(p)["skillPoints"], p["tdCard"]["skillPoints"])

    def test_subject_art_and_nonfinite_validation(self):
        raw = td._demo_blueprint("摩托车")
        raw["appearance"] = "深蓝地砖上，银色轮毂与车灯"
        self.assertNotIn("地砖", td.compile_blueprint(raw, "摩托车")[2])
        raw["tdCard"]["basicAttack"]["motion"] = "驾驶员挥手"
        with self.assertRaisesRegex(ArtError, "驾驶员"):
            td.compile_blueprint(raw, "摩托车")
        raw["tdCard"]["basicAttack"]["motion"] = "车身引爆"
        with self.assertRaisesRegex(ArtError, "爆炸"):
            td.compile_blueprint(raw, "摩托车")
        raw["tdCard"]["basicAttack"].pop("motion")
        raw["health"] = float("nan")
        with self.assertRaisesRegex(ArtError, "有限"):
            td.compile_blueprint(raw, "摩托车")

    def test_generated_attack_corrections_preserve_strict_inputs(self):
        raw = td._demo_blueprint("岩卫")
        basic = raw["tdCard"]["basicAttack"]
        basic.update(isRanged=False, action="multi", strikes=1, burstCount=3, cooldown=0, eventFrame=7)
        ultimate = raw["tdCard"]["ultimate"]["instantAttack"]
        ultimate.update(isRanged=True, dashDistance=2, eventFrame=-1)
        with self.assertRaises(ArtError):
            td.compile_blueprint(raw, "岩卫")
        td.normalize_generated_attacks(raw, "岩卫，第7帧攻击")
        self.assertEqual(basic["eventFrame"], 7)
        td.normalize_generated_attacks(raw, "岩卫")
        compiled = td.compile_blueprint(raw, "岩卫")[0]["tdCard"]
        attack = compiled["basicAttack"]
        self.assertEqual([attack[k] for k in ("eventFrame","cooldown","strikes","burstCount")],
                         [3, td.ATTACK["cooldown"], 2, 1])
        self.assertEqual((ultimate["dashDistance"], ultimate["eventFrame"]), (0, 1))

    def test_td_attack_reuses_nearest_valid_effects_without_another_draw(self):
        _, subject, _, arts = td.compile_blueprint(td._demo_blueprint("岩卫"), "岩卫")
        source = combat_trace.demo_sheet("ranged")
        atlas = combat_trace.demo_sheet()
        for missing in ({1}, {1, 2}, set(range(5))):
            valid_tile = fox_sheet.effect_tile
            rows = iter(range(5))
            def tile(*args):
                row = next(rows)
                if row in missing:
                    raise ArtError("empty cell")
                return valid_tile(*args)
            with self.subTest(missing=missing), tempfile.TemporaryDirectory() as folder, patch.object(
                fox_sheet, "effect_tile", tile
            ), patch.object(combat_trace, "demo_sheet", return_value=source) as draw:
                trace = combat_trace.Trace(folder, "岩卫", "test")
                def generate():
                    return chat_form._generate_art_slot("ranged", arts[1], subject, atlas, atlas, None,
                        draw, lambda _: None, trace, fast_local_anchors=True, reuse_nearby_effects=True)
                if len(missing) == 5:
                    with self.assertRaises(fox_sheet.NoUsableEffectCells):
                        generate()
                else:
                    result = generate()
                    with Image.open(io.BytesIO(base64.b64decode(result["sheet"]))) as img:
                        def cell(row):
                            return img.crop((260, row*52, 312, (row+1)*52)).tobytes()
                        for row in missing:
                            nearest = min(sorted(set(range(5)) - missing), key=lambda r: abs(r-row))
                            self.assertEqual(cell(row), cell(nearest))
                self.assertEqual(draw.call_count, 1)

    def test_overbudget_blueprint_fits_without_rewrite_and_anchors_fall_back(self):
        for duration in (False, True):
            description = "岩卫持续" if duration else "岩卫"
            raw = td._demo_blueprint(description)
            raw["health"] = 1000
            raw["tdCard"]["basicAttack"]["eventFrame"] = 3
            unfitted = td.compile_blueprint(raw, description, {"free_mode": True})[0]
            self.assertGreater(unfitted["tdCard"]["skillPoints"], 120 * 1.15)
            prompts, draws = [], []
            def ask(system, user, label, reference, *, max_tokens=None):
                if label.startswith("协调模型"):
                    raise TimeoutError("coordinator unavailable")
                if reference is not None:
                    raise TimeoutError("anchor timeout")
                self.assertEqual(max_tokens, 1500)
                prompts.append(system)
                return json.dumps(raw, ensure_ascii=False)
            def draw(prompt, reference, slot, label, **options):
                draws.append(slot)
                return combat_trace.demo_sheet(slot)
            reference = combat_trace.demo_sheet()
            def base(appearance, subject):
                return fox_sheet.normalize_sheet(reference, fit_canvas=True), reference
            with self.subTest(duration=duration), tempfile.TemporaryDirectory() as directory:
                p = unpack(self, td.generate_td_card(description, room_rules={"skill_point_limit": 120},
                           services=dict(ask=ask, draw=draw, base=base), trace_dir=directory,
                           settings={"td_fast_local_anchors": False}))
                self.assertEqual(len(prompts), 1)
                self.assertLessEqual(p["tdCard"]["skillPoints"], 120)
                self.assertEqual(len(draws), 1 if duration else 2)
                self.assertEqual(p["tdCard"]["basicAttack"]["eventFrame"], 3)
                trace = combat_trace.read(Path(directory))
                self.assertEqual(sum("本地轮廓回退" in s["title"] for s in trace["steps"]), len(draws))

    def test_both_waves_overlap_and_same_kind_arts_remain_distinct(self):
        for ranged in (False, True):
            with self.subTest(ranged=ranged), tempfile.TemporaryDirectory() as directory:
                desc = "冰羽岩卫"
                ref = combat_trace.demo_sheet()
                raw = td._demo_blueprint(desc)
                raw["health"] = 1000
                raw["tdCard"]["basicAttack"]["isRanged"] = ranged
                raw["tdCard"]["ultimate"]["instantAttack"]["isRanged"] = ranged
                started = {key: threading.Event() for key in ("blueprint", "base_art", "basic_art", "ultimate_art")}
                prompts, draws, messages = [], [], []
                cancel = threading.Event()

                def meet(worker, other):
                    started[worker].set()
                    self.assertTrue(started[other].wait(5), f"{other} never overlapped {worker}")

                def ask(system, user, label, reference, *, worker, cancel_event):
                    self.assertIs(cancel_event, cancel)
                    if worker == "coordinator":
                        return json.dumps(dict(name=desc, subject=desc, subjectKind="creature", appearance="冰蓝甲片覆盖的岩卫，长尾用力支撑",
                                               palette="冰蓝与金色", weaponOrOrgan="铜爪"))
                    self.assertEqual(worker, "blueprint")
                    meet(worker, "base_art")
                    prompts.append(system)
                    return json.dumps(raw)

                def base(appearance, subject, *, worker, local_review):
                    meet(worker, "blueprint")
                    self.assertTrue(local_review)
                    self.assertTrue(all(key in appearance for key in ("冰蓝与金色", "铜爪")))
                    return fox_sheet.normalize_sheet(ref, fit_canvas=True), ref

                def draw(prompt, reference, slot, label, *, worker):
                    meet(worker, "basic_art" if worker == "ultimate_art" else "ultimate_art")
                    draws.append((worker, slot))
                    return combat_trace.demo_sheet("melee" if worker == "basic_art" else "ranged")

                png = td.generate_td_card(desc, room_rules={"skill_point_limit": 120},
                                          services=dict(ask=ask, base=base, draw=draw), trace_dir=directory,
                                          progress=messages.append, cancel_event=cancel)
                card = unpack(self, png)["tdCard"]
                self.assertEqual(len(prompts), 1)
                self.assertTrue(all("铜爪" in prompt and "冰蓝与金色" in prompt for prompt in prompts))
                slot = "ranged" if ranged else "melee"
                self.assertCountEqual(draws, [("basic_art", slot), ("ultimate_art", slot)])
                self.assertNotEqual(card["basicAttack"]["sheet"], card["ultimate"]["instantAttack"]["sheet"])
                steps = combat_trace.read(directory)["steps"]
                self.assertEqual({s["worker"] for s in steps if "极速本地轮廓" in s["title"]}, {"basic_art", "ultimate_art"})

    def test_duration_transient_drawing_retries_in_place(self):
        with tempfile.TemporaryDirectory() as directory:
            desc = "岩卫持续"
            ref = combat_trace.demo_sheet()
            settings = dict(model=server.DEFAULT_MODEL, api_url=server.DEFAULT_URL, api_key="test")
            trace = combat_trace.Trace(directory, desc, "td_card")
            reports, calls = [], []
            def ask(system, user, label, reference):
                calls.append(label)
                return json.dumps(td._demo_blueprint(desc))
            def base(appearance, subject):
                calls.append("base")
                return fox_sheet.normalize_sheet(ref, fit_canvas=True), ref
            services = server.generation_services(settings, reports.append, Path(directory), trace)
            services.update(ask=ask, base=base)
            failure = server.transport_failure("绘图", ConnectionResetError())
            with patch.object(server, "request_drawing", side_effect=[failure, combat_trace.demo_sheet("melee")]) as drawing, \
                    patch.object(server, "_retry_wait") as backoff:
                card = unpack(self, td.generate_td_card(desc, room_rules={"free_mode": True}, services=services,
                                                        trace_dir=directory, progress=reports.append))["tdCard"]
            self.assertEqual((card["ultimate"]["ultimateType"], drawing.call_count), ("duration", 2))
            self.assertEqual(calls.count("base"), 1)
            self.assertEqual(calls.count("AI 设计塔防单位卡牌"), 1)
            self.assertTrue(any("重试 1/1" in msg for msg in reports))
            self.assertEqual({s["worker"] for s in trace.record["steps"] if s.get("worker", "").endswith("_art")
                              and "绘制" in s["title"]}, {"basic_art"})
            backoff.assert_called_once()

    def test_temporary_and_permanent_provider_responses(self):
        for status in (408, 429, 500, 502, 503, 504, 524):
            self.assertTrue(server.transient_provider_error(status, {}, "temporary"))
        for status in (400, 401, 402, 403, 404):
            self.assertFalse(server.transient_provider_error(status, {}, "check configuration"))
        self.assertFalse(server.transient_provider_error(429, {"provider_code": "insufficient_quota"}, "payment required"))
        self.assertTrue(server.provider_envelope_error({"type": "overloaded_error"}, "").retryable)
        error = server.provider_envelope_error({"code": 429, "message": "insufficient balance on test-key"}, "test-key")
        self.assertFalse(error.retryable)
        self.assertNotIn("test-key", str(error))
        for error in (TimeoutError(), ConnectionResetError(), http.client.IncompleteRead(b"part")):
            self.assertTrue(server.transport_failure("测试", error).retryable)

    def test_libtv_timeout_retrieves_original_node_without_generating_twice(self):
        cli = server.libtv_drawing
        calls, waits = [], []
        def command(directory, args, step, **kwargs):
            calls.append(args)
            if "--run" in args or args[0] == "download" and len(waits) == 1:
                raise cli.LibTVTemporaryError("timeout")
            if args[0] == "download":
                (Path(args[args.index("--out") + 1]) / "result.png").write_bytes(b"result")
        with tempfile.TemporaryDirectory() as tmp, patch.object(cli, "canvas_id", return_value="canvas"), \
                patch.object(cli, "command", side_effect=command):
            folder = Path(tmp)
            result = cli.draw_on_canvas(folder, folder, {"id": "unit-test", "references": [], "prompt": "图集"},
                                        100, None, waits.append)
        self.assertEqual(result, b"result")
        self.assertEqual(sum("--run" in args for args in calls), 1)
        downloads = [args for args in calls if args[0] == "download"]
        self.assertEqual(downloads, [downloads[0]] * 2)
        self.assertEqual(waits, ["查询原生成节点", "下载原节点图片"])

    def test_slightly_over_budget_fits_on_first_pass(self):
        raw = td._demo_blueprint("铁卫")
        p = td.compile_blueprint(raw, "铁卫", {"free_mode": True})[0]
        limit = int(p["tdCard"]["skillPoints"] / 1.08)
        c = td.compile_blueprint(raw, "铁卫", {"skill_point_limit": limit}, first_attempt=True)[0]["tdCard"]
        self.assertLessEqual(c["skillPoints"], limit)


class TdQueueTests(unittest.TestCase):
    def test_concurrent_admission_and_fifo_after_worker_error_without_sockets(self):
        order = []
        started, release = threading.Event(), threading.Event()
        def run(job_id):
            order.append(job_id)
            if len(order) == 1:
                started.set()
                if not release.wait(8):
                    raise AssertionError("worker timeout")
                raise ArtError("deliberate failure")
            return {"status": "ready"}

        with ThreadPoolExecutor(max_workers=1) as executor, patch.object(server, "EXECUTOR", executor), \
             patch.object(server, "JOBS", {}), patch.object(server, "MAX_QUEUED_JOBS", 3):
            first = server.enqueue_job("开始", run, ())
            try:
                self.assertTrue(started.wait(2))
                with ThreadPoolExecutor(max_workers=8) as clients:
                    replies = list(clients.map(lambda _: server.enqueue_job("开始", run, ()), range(8)))
                waiting = sorted((r for r in replies if r), key=lambda r: r["queue_position"])
                self.assertEqual([r["queue_position"] for r in waiting], [1, 2])
                self.assertEqual(replies.count(None), 6)
            finally:
                release.set()
                executor.submit(lambda: None).result(timeout=3)
            self.assertEqual(order, [r["job_id"] for r in (first, *waiting)])
            self.assertEqual([server.JOBS[k]["status"] for k in order], ["failed", "ready", "ready"])
            self.assertEqual(server._queue_depth(), 0)


class TdHttpTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.pool = ThreadPoolExecutor(max_workers=1)
        self.settings = dict(service_token="local-test", api_key="", openai_api_key="", model=server.DEFAULT_MODEL,
                             ark_api_key="", api_url=server.DEFAULT_URL)
        for name, value in (("JOBS", {}), ("ROOT", self.root), ("WORKSHOP_DIR", self.root / "workshop_generated"),
                            ("EXECUTOR", self.pool), ("MAX_QUEUED_JOBS", 3)):
            p = patch.object(server, name, value)
            p.start()
            self.addCleanup(p.stop)
        config = patch.object(server, "configuration", side_effect=lambda: dict(self.settings))
        config.start()
        self.addCleanup(config.stop)
        self.addCleanup(self.pool.shutdown)
        self.httpd = server.GenerationHTTPServer(("127.0.0.1", 0), server.Handler)
        self.thread = threading.Thread(target=self.httpd.serve_forever, args=(.02,), daemon=True)
        self.thread.start()
        self.addCleanup(self.httpd.server_close)
        self.addCleanup(self.thread.join)
        self.addCleanup(self.httpd.shutdown)

    def request(self, path, body=None, *, token=True, method=None):
        conn = http.client.HTTPConnection("127.0.0.1", self.httpd.server_port, timeout=5)
        headers = {"Content-Type": "application/json"}
        if token:
            headers["Authorization"] = "Bearer local-test"
        try:
            conn.request(method or ("GET" if body is None else "POST"), path,
                         None if body is None else json.dumps(body, ensure_ascii=False).encode(), headers)
            response = conn.getresponse()
            return response.status, json.loads(response.read())
        finally:
            conn.close()

    def test_playable_is_downloadable_before_base_and_upgrades_without_design_changes(self):
        original = combat_trace.demo_sheet
        for description in ("守卫，攻击回复", "远程射手持续强化"):
            entered, release = threading.Event(), threading.Event()
            def hold_base(slot=None):
                if slot is None:
                    entered.set()
                    self.assertTrue(release.wait(10))
                return original(slot)
            with self.subTest(description=description), patch.object(combat_trace, "demo_sheet", hold_base):
                _, ack = self.request("/v1/td/cards", {"description": description, "demo": True})
                path = "/v1/td/jobs/" + ack["job_id"]
                try:
                    self.assertTrue(entered.wait(5))
                    _, poll = self.request(path)
                    self.assertTrue(poll["playable_ready"])
                    self.assertEqual(poll["status"], "running")
                    self.assertNotIn("png_base64", poll)
                    self.assertEqual(self.request(path + "/playable", token=False)[0], 401)
                    code, playable = self.request(path + "/playable")
                    self.assertEqual((code, playable["job_id"]), (200, ack["job_id"]))
                    png = base64.b64decode(playable["png_base64"])
                    early = unpack(self, png)
                    self.assertEqual(early["version"], 5)
                    self.assertEqual(poll["blueprint_preview"], td.blueprint_preview(early))
                finally:
                    release.set()
                    self.pool.submit(lambda: None).result(timeout=8)
                ready = self.request(path)[1]
                self.assertEqual(ready["status"], "ready")
                full = unpack(self, base64.b64decode(ready["png_base64"]))
                for payload in (early, full):
                    card = payload["tdCard"]
                    for attack in (card["basicAttack"], card["ultimate"]["instantAttack"]):
                        if not attack["enabled"]:
                            continue
                        self.assertEqual(len(attack.pop("anchors")), 5)
                        if payload is early:
                            self.assertTrue(attack.pop("fallbackArt"))
                            self.assertNotIn("sheet", attack)
                        else:
                            self.assertTrue(attack.pop("sheet"))
                self.assertEqual(full, early)
                self.assertEqual(self.request(path + "/playable")[1], playable)

    def test_real_base_download_is_locked_and_available_during_wave_two(self):
        entered, release = threading.Event(), threading.Event()
        original = combat_trace.demo_sheet

        def hold_attacks(slot=None):
            if slot is not None:
                entered.set()
                self.assertTrue(release.wait(8))
            return original(slot)

        with patch.object(combat_trace, "demo_sheet", hold_attacks):
            _, ack = self.request("/v1/td/cards", {"description": "岩卫", "demo": True})
            path = "/v1/td/jobs/" + ack["job_id"]
            folder = self.root / "td_generated" / ack["job_id"]
            try:
                self.assertTrue(entered.wait(5))
                poll = self.request(path)[1]
                self.assertEqual((poll["status"], poll["base_ready"]), ("running", True))
                self.assertNotIn("png_base64", poll)
                self.assertEqual(self.request(path + "/base", token=False)[0], 401)
                open_file, seen = Path.open, []
                def observe(p, *args, **kwargs):
                    if p.name in ("td-card-base.png", "td-card-playable.png"):
                        seen.append((p.name, combat_trace.folder_lock(folder)._is_owned()))
                    return open_file(p, *args, **kwargs)
                with patch.object(Path, "open", observe):
                    playable = self.request(path + "/playable")[1]
                    code, base = self.request(path + "/base")
                self.assertCountEqual(seen, [("td-card-base.png", True), ("td-card-playable.png", True)])
                self.assertEqual((code, base["status"], base["job_id"]), (200, "base_ready", ack["job_id"]))
                png = base64.b64decode(base["png_base64"])
                design = unpack(self, png)
                self.assertEqual(design, unpack(self, base64.b64decode(playable["png_base64"])))
                self.assertEqual(design["version"], 5)
                for attack in (design["tdCard"]["basicAttack"], design["tdCard"]["ultimate"]["instantAttack"]):
                    self.assertTrue(attack["fallbackArt"])
                    self.assertNotIn("sheet", attack)
                with Image.open(io.BytesIO(png)) as image, Image.open(folder / "base-atlas.png") as atlas:
                    self.assertEqual(image.convert("RGBA").tobytes(), atlas.convert("RGBA").tobytes())
                self.assertNotEqual(base["png_base64"], playable["png_base64"])
            finally:
                release.set()
                self.pool.submit(lambda: None).result(timeout=8)
        self.assertIn("sheet", unpack(self, base64.b64decode(self.request(path)[1]["png_base64"]))["tdCard"]["basicAttack"])

    def test_fast_single_sheet_publishes_one_base_for_both_ultimate_types(self):
        self.assertTrue(self.request("/health")[1]["td_fast_single_sheet"])
        self.assertEqual(self.request("/v1/td/cards", {"description": "岩卫", "demo": True, "fast_single_sheet": "true"})[0], 400)
        for kind, desc in (("instant", "岩卫"), ("duration", "岩卫持续强化")):
            body = {"description": desc, "demo": True}
            if kind == "instant":
                body["fast_single_sheet"] = True
            else:
                self.settings["td_fast_single_sheet"] = True
            with self.subTest(kind=kind), patch.object(combat_trace, "demo_sheet", wraps=combat_trace.demo_sheet) as draw:
                code, ack = self.request("/v1/td/cards", body)
                self.assertEqual(code, 202)
                self.pool.submit(lambda: None).result(timeout=8)
                draw.assert_called_once_with()
                path = "/v1/td/jobs/" + ack["job_id"]
                ready = self.request(path)[1]
                self.assertEqual(ready["status"], "ready")
                self.assertTrue(ready["fast_single_sheet"])
                self.assertEqual(ready["png_base64"], self.request(path + "/base")[1]["png_base64"])
                card = unpack(self, base64.b64decode(ready["png_base64"]))["tdCard"]
                self.assertEqual(card["ultimate"]["ultimateType"], kind)
                self.assertTrue(card["basicAttack"]["fallbackArt"])

    def test_missing_trace_rejects_checkpoint_actions(self):
        _, ack = self.request("/v1/td/cards", {"description": "守卫", "demo": True})
        self.pool.submit(lambda: None).result(timeout=8)
        path = "/v1/td/jobs/" + ack["job_id"]
        folder = self.root / "td_generated" / ack["job_id"]
        (folder / "trace.json").unlink()
        for memory in (True, False):
            if not memory:
                with server.LOCK:
                    server.JOBS.clear()
            for action in ("/degrade", "/resume"):
                with self.subTest(memory=memory, action=action):
                    self.assertEqual(self.request(path + action, {})[0], 409)

    def test_preview_and_deadline_degrade_keep_finished_slot(self):
        base_started, allow_base = threading.Event(), threading.Event()
        basic_saved, allow_ultimate = threading.Event(), threading.Event()
        original_sheet, original_save = combat_trace.demo_sheet, td.save_checkpoint

        def sheet(slot=None):
            if slot is None:
                base_started.set()
                self.assertTrue(allow_base.wait(8))
            elif slot == "ranged":
                self.assertTrue(allow_ultimate.wait(8))
            return original_sheet(slot)

        def save(folder, state):
            original_save(folder, state)
            if state["basic_drawn"]:
                basic_saved.set()

        with patch.object(combat_trace, "demo_sheet", sheet), patch.object(td, "save_checkpoint", save):
            try:
                _, ack = self.request("/v1/td/cards", {"description": "岩卫，攻击回复", "demo": True})
                path = "/v1/td/jobs/" + ack["job_id"]
                folder = self.root / "td_generated" / ack["job_id"]
                self.assertTrue(base_started.wait(5))
                preview = self.request(path)[1]["blueprint_preview"]
                self.assertEqual(preview, combat_trace.read(folder)["blueprint_preview"])
                self.assertEqual((preview["name"], preview["basicRanged"], preview["ultimateType"]), ("岩卫", False, "instant"))
                self.assertTrue(self.request("/health")[1]["td_degrade_and_resume"])
                self.assertEqual(self.request(path + "/degrade", token=False, method="POST")[0], 401)
                self.assertEqual(self.request(path + "/degrade", {})[0], 409)
                allow_base.set()
                self.assertTrue(basic_saved.wait(5))
                state, _ = td.load_checkpoint(folder)
                code, ready = self.request(path + "/degrade", {})
                self.assertEqual((code, ready["status"], ready["degraded"]), (200, "ready", True))
                png = base64.b64decode(ready["png_base64"])
                payload = unpack(self, png)
                self.assertEqual(payload["version"], 5)
                card = payload["tdCard"]
                self.assertEqual(card["basicAttack"]["sheet"], state["basic_drawn"]["sheet"])
                ultimate = card["ultimate"]["instantAttack"]
                self.assertTrue(ultimate["fallbackArt"])
                self.assertNotIn("sheet", ultimate)
                self.assertEqual(len(ultimate["anchors"]), 5)
                self.assertEqual((card["cost"], card["ultimate"]["spCost"]), (preview["cost"], preview["spCost"]))
                self.assertEqual(self.request(path + "/degrade", {}), (200, ready))
            finally:
                allow_base.set()
                allow_ultimate.set()
                self.pool.submit(lambda: None).result(timeout=8)
            self.assertEqual(self.request(path), (200, ready))
            with server.LOCK:
                server.JOBS.clear()
            self.assertEqual(self.request(path), (200, ready))
            self.assertEqual(self.request(path + "/degrade", {"deadline_ms": state["base_ready_ms"] - 1})[0], 409)

    def test_real_pipeline_repairs_one_slot_without_redrawing_wave_one(self):
        desc = "岩卫，攻击回复"
        calls = []
        source = combat_trace.demo_sheet()
        def ask(system, user, label, reference):
            if label.startswith("协调模型"):
                raise TimeoutError("unavailable")
            calls.append("blueprint")
            return json.dumps(td._demo_blueprint(desc))

        def base(appearance, subject):
            calls.append("base")
            return fox_sheet.normalize_sheet(source, fit_canvas=True), source

        def draw(slot, art, subject, atlas, reference, ask, draw_service, report, trace, *, worker, **options):
            calls.append(worker)
            if worker == "ultimate_art" and calls.count(worker) == 1:
                raise ArtError("一次可恢复的绘制失败")
            sheet = fox_sheet.normalize_sheet(combat_trace.demo_sheet(slot), fit_canvas=True, attack=True)
            return dict(sheet=base64.b64encode(sheet).decode(), anchors=chat_form._fallback_anchors(sheet, 2))

        with patch.object(chat_form, "_generate_art_slot", draw):
            png = td.generate_td_card(desc, room_rules={"free_mode": True}, trace_dir=self.root,
                                      services=dict(ask=ask, base=base, draw=None))
        self.assertCountEqual(calls, ["blueprint", "base", "basic_art", "ultimate_art", "ultimate_art"])
        self.assertTrue(unpack(self, png)["tdCard"]["ultimate"]["instantAttack"]["sheet"])

    def test_duration_degrade_without_basic_sheet_keeps_buff_and_sp(self):
        reached, release = threading.Event(), threading.Event()
        sheet = combat_trace.demo_sheet
        def block_basic(slot=None):
            if slot is not None:
                reached.set()
                self.assertTrue(release.wait(6))
            return sheet(slot)

        with patch.object(combat_trace, "demo_sheet", block_basic):
            try:
                _, ack = self.request("/v1/td/cards", {"description": "岩卫持续强化", "demo": True})
                path = "/v1/td/jobs/" + ack["job_id"]
                self.assertTrue(reached.wait(5))
                state, atlas = td.load_checkpoint(self.root / "td_generated" / ack["job_id"])
                code, result = self.request(path + "/degrade", method="POST")
                self.assertEqual((code, result["degraded"]), (200, True))
                png = base64.b64decode(result["png_base64"])
                payload = unpack(self, png)
                self.assertEqual(png[:len(atlas)-12], atlas[:-12])
                basic = payload["tdCard"]["basicAttack"]
                self.assertTrue(basic.pop("fallbackArt"))
                self.assertEqual(len(basic.pop("anchors")), 5)
                self.assertNotIn("sheet", basic)
                self.assertEqual(payload, state["payload"])
            finally:
                release.set()
                self.pool.submit(lambda: None).result(timeout=7)

    def test_only_missing_art_is_retried_automatically_then_resumed_over_http(self):
        calls = []
        sheet = combat_trace.demo_sheet

        def fail_twice(slot=None):
            calls.append(slot)
            if slot == "ranged" and calls.count(slot) <= 2:
                raise ArtError("临时图集失败")
            return sheet(slot)

        with patch.object(combat_trace, "demo_sheet", fail_twice):
            _, ack = self.request("/v1/td/cards", {"description": "岩卫，攻击回复", "demo": True})
            path = "/v1/td/jobs/" + ack["job_id"]
            self.pool.submit(lambda: None).result(timeout=6)
            failed = self.request(path)[1]
            self.assertEqual((failed["status"], failed["can_resume"]), ("failed", True))
            with server.LOCK:
                server.JOBS.clear()  # Resume from disk after a service restart.
            self.assertEqual(self.request(path)[1], failed)
            self.assertEqual(self.request(path + "/resume", token=False, method="POST")[0], 401)
            with patch.object(server, "MAX_QUEUED_JOBS", 0):
                self.assertEqual(self.request(path + "/resume", {})[0], 429)
            code, resumed = self.request(path + "/resume", {})
            self.assertEqual((code, resumed["job_id"], resumed["resumed"]), (202, ack["job_id"], True))
            self.pool.submit(lambda: None).result(timeout=6)
            self.assertEqual(self.request(path)[1]["status"], "ready")
            self.assertEqual(self.request(path + "/resume", {})[0], 409)
        self.assertCountEqual(calls, [None, "melee", "ranged", "ranged", "ranged"])

    def test_td_four_slots_and_fifth_queued(self):
        started = [threading.Event() for _ in range(5)]
        release = [threading.Event() for _ in range(5)]
        def job(job_id, description, settings, rules, demo, context):
            index = int(description)
            started[index].set()
            if not release[index].wait(7):
                raise RuntimeError("worker timed out")
            return {"status": "ready"}
        with ThreadPoolExecutor(max_workers=4) as pool, patch.object(server, "EXECUTOR", pool), \
                patch.object(server, "MAX_QUEUED_JOBS", 5), patch.object(server, "run_td_job", side_effect=job):
            try:
                acks = [self.request("/v1/td/cards", {"description": str(i), "demo": True})[1] for i in range(5)]
                self.assertTrue(all(gate.wait(2) for gate in started[:4]))
                self.assertFalse(started[4].is_set())
                self.assertEqual([ack["queue_position"] for ack in acks], [0, 0, 0, 0, 1])
                self.assertEqual(self.request("/health")[1]["active_jobs"], 4)
                release[2].set()
                self.assertTrue(started[4].wait(2))
                self.assertEqual(self.request("/v1/td/jobs/" + acks[4]["job_id"])[1]["status"], "running")
            finally:
                for gate in release:
                    gate.set()

    def test_replayed_submissions_share_one_job_even_when_full(self):
        body = {"request_id": "a"*32, "description": "岩卫", "room_match_id": 1, "owner_slot": 0, "demo": True}
        gate = threading.Event()
        def complete(*args):
            if not gate.wait(8):
                raise RuntimeError("worker timed out")
            return {"status": "ready"}
        with patch.object(server, "MAX_QUEUED_JOBS", 1), \
                patch.object(server, "run_td_job", side_effect=complete) as run:
            try:
                with ThreadPoolExecutor(max_workers=4) as clients:
                    replies = list(clients.map(lambda _: self.request("/v1/td/cards", body), range(4)))
                self.assertTrue(all(r == replies[0] and r[0] == 202 for r in replies))
                self.assertEqual(self.request("/v1/td/cards", dict(body, description="青羽"))[0], 400)
                later = dict(body, request_id="b"*32)
                self.assertEqual(self.request("/v1/td/cards", later)[0], 429)
            finally:
                gate.set()
                self.pool.submit(lambda: None).result(timeout=3)
            self.assertEqual(self.request("/v1/td/cards", body), replies[0])
            self.assertEqual(run.call_count, 1)
            self.assertEqual(self.request("/v1/td/cards", later)[0], 202)

    def test_temporary_query_can_recover_same_ready_job(self):
        body = {"description": "岩卫", "demo": True}
        ack = self.request("/v1/td/cards", body)[1]
        self.pool.submit(lambda: None).result(timeout=5)
        path = "/v1/td/jobs/" + ack["job_id"]
        original = server.Handler.do_GET
        def query(handler):
            if path == handler.path and not fault.is_set():
                fault.set()
                handler.reply(503, {"error": "临时故障"})
            else:
                original(handler)
        fault = threading.Event()
        with patch.object(server.Handler, "do_GET", query):
            self.assertEqual(self.request(path)[0], 503)
            code, reply = self.request(path)
        self.assertEqual((code, reply["job_id"], reply["status"]), (200, ack["job_id"], "ready"))
        self.assertEqual(len(list((self.root / "td_generated").iterdir())), 1)

    def test_receipt_survives_restart_after_accepted_reply_is_lost(self):
        body = {"request_id": "c"*32, "description": "冰羽卫士", "demo": True}
        original = self.request("/v1/td/cards", body)
        self.pool.submit(lambda: None).result(timeout=5)
        with patch.object(server, "JOBS", {}), patch.object(server, "run_td_job") as duplicate:
            self.assertEqual(self.request("/v1/td/cards", body), original)
            code, reply = self.request("/v1/td/jobs/" + original[1]["job_id"])
            self.assertEqual((code, reply["status"]), (200, "ready"))
            duplicate.assert_not_called()

    def test_shared_fifo_positions_and_durable_demo(self):
        starts = [threading.Event() for _ in range(3)]
        gates = [threading.Event() for _ in range(3)]
        order = []
        def gate(i):
            order.append(i)
            starts[i].set()
            if not gates[i].wait(8):
                raise AssertionError("test did not release worker")
        original = td.generate_td_card_demo
        def delayed_demo(*args, **kwargs):
            gate(0)
            return original(*args, **kwargs)
        def combat(*args, **kwargs):
            gate(1)
            return b"combat bytes"
        def workshop(*args, **kwargs):
            gate(2)
            return b"workshop bytes"
        with patch.object(td, "generate_td_card_demo", side_effect=delayed_demo), \
             patch.object(server, "generate_combat_form", side_effect=combat), \
             patch.object(server, "generate_workshop_form", side_effect=workshop):
            try:
                code, a = self.request("/v1/td/cards", {"description": "铁卫持续", "demo": True,
                                                        "room_match_id": "test-room", "owner_slot": 2})
                self.assertEqual((code, a["status"], a["queue_position"]), (202, "running", 0))
                self.assertTrue(starts[0].wait(2))
                self.settings["api_key"] = "test-double"
                code, b = self.request("/v1/forms", {"description": "岩卫"})
                self.assertEqual((code, b["status"], b["queue_position"]), (202, "queued", 1))
                code, c = self.request("/v1/workshop/forms", {"description": "冰鹰"})
                self.assertEqual((code, c["status"], c["queue_position"]), (202, "queued", 2))
                paths = [prefix + ack["job_id"] for prefix, ack in zip(
                    ("/v1/td/jobs/", "/v1/jobs/", "/v1/workshop/jobs/"), (a, b, c))]
                self.assertEqual(self.request(paths[2])[1]["stage"], "排队中（前方还有 2 项）")
                self.assertEqual(self.request("/v1/td/cards", {"description": "溢出", "demo": True})[0], 429)
                for index in range(3):
                    self.assertTrue(starts[index].wait(4))
                    self.assertEqual(self.request(paths[index])[1]["queue_position"], 0)
                    health = self.request("/health")[1]
                    self.assertEqual((health["queue_depth"], health["td_pipeline_version"]), (3-index, 1))
                    self.assertTrue(health["td_pipeline"])
                    if index:
                        self.assertEqual(self.request(paths[index-1])[1]["status"], "ready")
                    if index < 2:
                        self.assertEqual(self.request(paths[index+1])[1]["queue_position"], 1)
                    gates[index].set()
                self.pool.submit(lambda: None).result(timeout=5)
                self.assertEqual(self.request("/health")[1]["queue_depth"], 0)
                self.assertEqual(self.request(paths[2])[1]["status"], "ready")
                self.assertEqual(order, [0, 1, 2])
            finally:
                for event in gates:
                    event.set()
                self.pool.submit(lambda: None).result(timeout=8)
        ready = self.request(paths[0])[1]
        self.assertEqual(ready["status"], "ready")
        self.assertEqual(ready["animation_mode"], fox_sheet.MODE)
        self.assertEqual(ready["pipeline_version"], server.PIPELINE_VERSION)
        self.assertEqual(ready["td_pipeline_version"], 1)
        self.assertEqual(ready["ultimate_type"], "duration")
        folder = self.root / "td_generated" / a["job_id"]
        self.assertEqual(base64.b64decode(ready["png_base64"]), (folder / "td-card.png").read_bytes())
        self.assertEqual(combat_trace.read(folder)["owner_slot"], 2)
        self.assertEqual(self.request("/v1/jobs/" + a["job_id"])[0], 404)
        self.assertEqual(self.request("/v1/td/jobs/" + b["job_id"])[0], 404)
        with server.LOCK:
            server.JOBS.clear()
        self.assertEqual(self.request(paths[0]), (200, ready))
        completed = self.request("/v1/forms/completed")[1]["jobs"]
        self.assertEqual({j["job_id"] for j in completed}, {b["job_id"], c["job_id"]})

    def test_failed_td_job_recovers_and_fifo_continues(self):
        with patch.object(td, "_demo_blueprint", side_effect=ArtError("蓝图错误")):
            _, failed = self.request("/v1/td/cards", {"description": "岩卫", "demo": True})
            self.pool.submit(lambda: None).result(timeout=5)
        path = "/v1/td/jobs/" + failed["job_id"]
        result = self.request(path)
        self.assertEqual(result, (200, {"job_id": failed["job_id"], "status": "failed", "error": "蓝图错误", "can_resume": False}))
        with server.LOCK:
            server.JOBS.clear()
        self.assertEqual(self.request(path), result)
        _, ok = self.request("/v1/td/cards", {"description": "冰鹰", "demo": True})
        self.pool.submit(lambda: None).result(timeout=5)
        self.assertEqual(self.request("/v1/td/jobs/" + ok["job_id"])[1]["status"], "ready")

    def test_auth_request_bounds_and_exact_job_ids(self):
        cards = "/v1/td/cards"
        self.assertEqual(self.request(cards, {"description": "冰鹰"}, token=False)[0], 401)
        self.assertEqual(self.request("/v1/td/jobs/" + "a"*32, token=False)[0], 401)
        for body in ({"description": ""}, {"description": "鹰"*1001}, {"description": "鹰", "padding": "a"*32768},
                     {"description": "鹰", "demo": "true"}, {"description": "鹰", "free_mode": "false"}):
            self.assertEqual(self.request(cards, body)[0], 400)
        for invalid in ("../config.json", "a"*31, "A"*32, "%2e%2e%2fconfig.json", "a"*32 + "/x"):
            self.assertIsNone(server.durable_td_job(invalid))
            self.assertEqual(self.request("/v1/td/jobs/" + invalid)[0], 404)


class TdBlindReviewRegressionTests(unittest.TestCase):
    def test_cross_field_attack_invariants_rejected(self):
        cases = [
            {"isRanged": False, "action": "multi", "strikes": 1},
            {"isRanged": False, "burstCount": 2},
            {"isRanged": False, "action": "normal", "dashDistance": 1.2},
            {"isRanged": False, "tracking": True},
            {"isRanged": False, "fieldOnly": True, "damage": 0., "effects": [{"kind": "wave", "trigger": "release", "radius": 2., "damage": 10.}]},
            {"isRanged": True, "dashDistance": 1.2},
            {"isRanged": True, "flight": "ricochet", "aimedImpact": True},
            {"isRanged": True, "fieldAtAim": True, "fieldOnly": False},
            {"isRanged": True, "fieldOnly": True, "damage": 10., "effects": [{"kind": "wave", "trigger": "release", "radius": 2., "damage": 10.}]},
        ]
        for patch_fields in cases:
            raw = td._demo_blueprint("铁卫")
            raw["tdCard"]["basicAttack"].update(patch_fields)
            with self.subTest(patch_fields=patch_fields):
                with self.assertRaises(ArtError):
                    td.compile_blueprint(raw, "铁卫", {"free_mode": True})

    def test_fit_preserves_multi_strikes_and_float32_duration_buff(self):
        raw = td._demo_blueprint("铁卫")
        raw["health"] = 2000.
        raw["tdCard"]["basicAttack"].update(isRanged=False, action="multi", strikes=4, damage=500.)
        payload, _, _, _ = td.compile_blueprint(raw, "铁卫", {"skill_point_limit": 50})
        self.assertEqual(payload["tdCard"]["basicAttack"]["action"], "multi")
        self.assertGreaterEqual(payload["tdCard"]["basicAttack"]["strikes"], 2)

        dur = td._demo_blueprint("铁卫持续")
        dur["health"] = 1e10
        payload2, _, _, _ = td.compile_blueprint(dur, "铁卫持续", {"skill_point_limit": 200})
        u = payload2["tdCard"]["ultimate"]
        self.assertTrue(td._has_duration_buff(u))
        self.assertGreater(td._f32(u["damageMultiplier"]), 1.0)

    def test_effect_kind_canonicalization_and_quick_float32_cap(self):
        raw = td._demo_blueprint("铁卫")
        raw["tdCard"]["basicAttack"]["effects"] = [{"kind": " freeze ", "trigger": "hit", "duration": 1.0}]
        with self.assertRaises(ArtError):
            td.compile_blueprint(raw, "铁卫", {"free_mode": True})

        raw2 = td._demo_blueprint("铁卫")
        raw2["tdCard"]["basicAttack"]["effects"] = [{"kind": " quick ", "trigger": "release", "duration": 2.0, "strength": 9.0}]
        payload, _, _, _ = td.compile_blueprint(raw2, "铁卫", {"free_mode": True})
        eff = payload["tdCard"]["basicAttack"]["effects"][0]
        self.assertEqual(eff["kind"], "quick")
        self.assertLessEqual(td._f32(eff["strength"]), 8.999998)

    def test_free_mode_preserves_offensive_and_defensive_sp_cost_and_zero_limit(self):
        raw = td._demo_blueprint("攻击回复，技力消耗20的铁卫")
        payload, _, _, _ = td.compile_blueprint(raw, "攻击回复，技力消耗20的铁卫", {"free_mode": True, "skill_point_limit": 0})
        self.assertEqual(payload["tdCard"]["ultimate"]["spRecovery"], "offensive")
        self.assertEqual(payload["tdCard"]["ultimate"]["spCost"], 20.0)

        raw_tiny = td._demo_blueprint("铁卫持续")
        raw_tiny["tdCard"]["ultimate"]["spPerSecond"] = 1e-50
        payload_tiny, _, _, _ = td.compile_blueprint(raw_tiny, "铁卫持续", {"free_mode": True})
        self.assertGreaterEqual(td._f32(payload_tiny["tdCard"]["ultimate"]["spPerSecond"]), td.MIN_TIME)

    def test_durable_td_job_works_with_non_canonical_root(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp) / "sub" / ".." / "actual"
            (Path(tmp) / "actual").mkdir()
            job_id = "b" * 32
            folder = Path(tmp) / "actual" / "td_generated" / job_id
            td.generate_td_card_demo("铁卫", trace_dir=folder)
            with patch.object(server, "ROOT", root):
                recovered = server.durable_td_job(job_id)
                self.assertIsNotNone(recovered)
                self.assertEqual(recovered["status"], "ready")


if __name__ == "__main__":
    unittest.main()
