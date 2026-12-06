"""Unit tests for the 3.2 direct-chat character generation pipeline (chat_form.py)."""
import json
from pathlib import Path
import struct
import tempfile
import unittest

import chat_form
import combat_trace
from drawn_animation import ArtError


def read_fcmb(png_bytes):
    pos = png_bytes.index(b"fcMb")
    length = struct.unpack(">I", png_bytes[pos - 4:pos])[0]
    return json.loads(png_bytes[pos + 4:pos + 4 + length].decode("utf-8"))


class ChatFormPipelineTests(unittest.TestCase):
    def test_demo_generation_packs_native_v4_workshop_png(self):
        with tempfile.TemporaryDirectory() as folder:
            trace = combat_trace.Trace(Path(folder), "星焰狐灵", "demo")
            png = chat_form.generate(
                "星焰狐灵",
                ask=None,
                draw=None,
                base=None,
                progress=lambda *_: None,
                trace=trace,
                demo=True,
            )
            payload = read_fcmb(png)
            self.assertEqual(payload["version"], 4)
            self.assertFalse(payload["workshopWhitebox"])
            self.assertFalse(payload["melee"]["enabled"])
            self.assertFalse(payload["ranged"]["enabled"])
            self.assertTrue(payload["workshopMeleeArt"]["enabled"])
            self.assertTrue(payload["workshopRangedArt"]["enabled"])
            design = payload["workshop"]
            self.assertEqual(design["name"], "星焰狐灵")
            self.assertTrue(design["dodgeConfigured"])
            self.assertGreater(len(design["nodes"]), 8)
            self.assertLessEqual(len(design["nodes"]), chat_form.MAX_NODES)

    def test_slot_pruning_routes(self):
        cases = [
            ("melee_only", [{"binding": "left_tap", "name": "重斩", "kind": "melee", "damage": 26, "cooldown": 0.8}]),
            ("ranged_only", [{"binding": "right_tap", "name": "震波", "kind": "field", "fieldAtAim": True, "range": 10,
                              "cooldown": 3.5, "effects": [{"kind": "wave", "trigger": "release", "damage": 38, "radius": 4.5, "duration": 0.8}]}]),
            ("appearance_only", []),
        ]
        for expected_route, skills in cases:
            with self.subTest(route=expected_route):
                raw = {
                    "name": "岩鼓巨人",
                    "subject": "岩鼓巨人",
                    "subjectKind": "creature",
                    "appearance": "由古老石鼓与灰岩构成的巨人，双臂握着石槌，轮廓厚重清晰。",
                    "health": 240,
                    "move": 0.96,
                    "dodgeCount": 2,
                    "dodgeCooldown": 3.2,
                    "skills": skills,
                    "passives": [],
                }
                compiled = chat_form.compile_blueprint(raw, "岩鼓巨人")
                self.assertEqual(compiled["route"], expected_route)
                if expected_route == "appearance_only":
                    self.assertTrue(compiled["design"]["appearanceOnly"])
                    self.assertEqual(compiled["design"]["nodes"], [])

    def test_puzzle_modules_require_client_opt_in(self):
        raw = {
            "name": "火翼狐",
            "subject": "火翼狐",
            "subjectKind": "creature",
            "appearance": "长着火红翅膀的狐狸，尾尖有明亮的金色火焰。",
            "weight": 2,
            "puzzleBody": ["fly"],
            "skills": [{"binding": "left_tap", "name": "爪击", "kind": "melee", "puzzleElements": ["fire"]}],
        }
        old_rules = {"free_mode": True}
        new_rules = {**old_rules, "puzzle_modules": True}
        legacy = chat_form.compile_blueprint(raw, "火翼狐", old_rules)["design"]
        puzzle = chat_form.compile_blueprint(raw, "火翼狐", new_rules)["design"]

        self.assertNotIn("puzzleElements", chat_form.blueprint_prompt("火翼狐", old_rules))
        self.assertIn("puzzleElements", chat_form.blueprint_prompt("火翼狐", new_rules))
        self.assertEqual(legacy["weight"], 1)
        self.assertFalse({6, 7} & {node["kind"] for node in legacy["nodes"]})
        self.assertIn(3, {node["kind"] for node in legacy["nodes"]})
        self.assertEqual(puzzle["weight"], 2)
        self.assertLessEqual({6, 7}, {node["kind"] for node in puzzle["nodes"]})

    def test_charge_auto_moves_to_hold_and_shield_break_requires_shield(self):
        raw = {
            "name": "黑甲武士",
            "subject": "黑甲武士",
            "subjectKind": "person",
            "appearance": "身穿暗铁黑甲的武士，腰悬太刀，头盔泛着暖金高光。",
            "health": 215,
            "move": 1.05,
            "dodgeCount": 3,
            "dodgeCooldown": 2.6,
            "skills": [
                {
                    "binding": "left_tap",  # charge on tap -> auto-remapped to left_hold
                    "name": "居合斩",
                    "kind": "melee",
                    "action": "charge",
                    "shape": "circle",
                    "damage": 70,
                    "cooldown": 1.6,
                    "reach": 2.4,
                    "effects": [
                        {"kind": "self_blink", "trigger": "release", "distance": 5.0},
                        {"kind": "whiffbacklash", "trigger": "release", "duration": 1.5},
                    ],
                }
            ],
            "passives": [
                # No self_shield exists -> onShieldBreak must be pruned so Unity Resolve passes!
                {"trigger": "onShieldBreak", "effects": [{"kind": "wave", "damage": 20, "radius": 3.6, "duration": 0.6}]},
                {"trigger": "onKill", "effects": [{"kind": "haste", "percent": 30, "duration": 4.0, "radius": 4.0}]},
            ],
        }
        compiled = chat_form.compile_blueprint(raw, "黑甲武士")
        self.assertEqual(compiled["skills"][0]["binding"], "left_hold")
        self.assertEqual(compiled["skills"][0]["gesture"], 1)
        # Only onKill passive (trigger type 7) survives; onShieldBreak (type 9) is pruned
        passive_types = [n["type"] for n in compiled["design"]["nodes"] if n["kind"] == 5 and n["parent"] == 0]
        self.assertEqual(passive_types, [7])

    def test_standalone_vehicle_and_explicit_numbers_enforced(self):
        raw = {
            "name": "烈焰机车",
            "subject": "摩托车",
            "subjectKind": "object",
            "appearance": "一辆红黑涂装的重型摩托车，车头嵌着烈焰灯罩，骑手身穿皮衣跨坐车上。",
            "health": 200,
            "move": 1.15,
            "skills": [],
            "passives": [],
        }
        with self.assertRaisesRegex(ArtError, "删除新增"):
            chat_form.compile_blueprint(raw, "一辆摩托车")

        raw["appearance"] = "一辆红黑涂装的重型摩托车本体，排气管冒出橙红星火，轮廓锐利。"
        compiled = chat_form.compile_blueprint(raw, "一辆摩托车")
        self.assertTrue(compiled["subject"]["standalone"])

        # Explicit extreme HP must be preserved in Free Mode
        eagle = {
            "name": "雷鹰",
            "subject": "老鹰",
            "subjectKind": "creature",
            "appearance": "翼展宽大的金色雷鹰，羽毛边缘带青白电弧。",
            "health": 200,
            "move": 1.1,
            "skills": [{"binding": "left_tap", "name": "鹰爪", "kind": "melee", "damage": 25, "cooldown": 0.7}],
            "passives": [],
        }
        with self.assertRaisesRegex(ArtError, "2000"):
            chat_form.compile_blueprint(eagle, "2000血的老鹰，左键伤害100000", room_rules={"free_mode": True})

        eagle["health"] = 2000
        eagle["skills"][0]["damage"] = 100000
        ok = chat_form.compile_blueprint(eagle, "2000血的老鹰，左键伤害100000", room_rules={"free_mode": True})
        self.assertEqual(ok["design"]["health"], 2000.0)
        self.assertEqual(ok["skills"][0]["damage"], 100000.0)

    def _bloated_blueprint(self):
        return {
            "name": "超载星魔",
            "subject": "星魔",
            "subjectKind": "creature",
            "appearance": "披着星云斗篷的浮空魔灵，双手环绕金色光环，轮廓清晰锐利。",
            "health": 460,
            "move": 1.38,
            "dodgeCount": 5,
            "dodgeCooldown": 1.8,
            "skills": [
                {
                    "binding": "left_tap",
                    "name": "星裂斩",
                    "kind": "melee",
                    "action": "combo",
                    "shape": "circle",
                    "damage": 75,
                    "cooldown": 0.55,
                    "reach": 3.5,
                    "effects": [
                        {"kind": "burn", "trigger": "hit", "tickDamage": 18, "duration": 4.0},
                        {"kind": "bleed", "trigger": "hit", "tickDamage": 18, "duration": 4.0},
                        {"kind": "drain", "trigger": "hit", "percent": 40},
                    ],
                },
                {
                    "binding": "right_tap",
                    "name": "星瀑散射",
                    "kind": "ranged",
                    "flight": "spread",
                    "damage": 85,
                    "cooldown": 0.75,
                    "range": 15.0,
                    "projectileSpeed": 22.0,
                    "projectileCount": 5,
                    "effects": [
                        {"kind": "explode", "trigger": "hit", "damage": 45, "radius": 4.8},
                        {"kind": "slow", "trigger": "hit", "percent": 50, "duration": 3.0},
                        {"kind": "mark", "trigger": "hit", "percent": 45, "duration": 5.0},
                    ],
                },
                {
                    "binding": "right_hold",
                    "name": "陨星力场",
                    "kind": "field",
                    "fieldAtAim": True,
                    "range": 13.0,
                    "cooldown": 3.0,
                    "effects": [
                        {"kind": "wave", "trigger": "release", "damage": 65, "radius": 6.5, "duration": 1.2},
                        {"kind": "pull", "trigger": "release", "strength": 9.0, "radius": 6.0},
                        {"kind": "self_shield", "trigger": "release", "shield": 110, "duration": 4.0},
                    ],
                },
            ],
            "passives": [
                {"trigger": "onDodge", "effects": [{"kind": "haste", "percent": 40, "duration": 4.0, "radius": 4.0}]},
                {"trigger": "onKill", "effects": [{"kind": "heal", "heal": 70, "radius": 4.0}]},
            ],
        }

    def test_competitive_budget_auto_fits_overpowered_design_under_host_limit(self):
        for host_limit in (120, 200, 300):
            with self.subTest(host_limit=host_limit):
                compiled = chat_form.compile_blueprint(
                    self._bloated_blueprint(),
                    "超载星魔",
                    room_rules={"skill_point_limit": host_limit, "free_mode": False},
                    strict_budget=False,
                    auto_fit=True,
                )
                ev = compiled["budget"]
                self.assertEqual(ev["limit"], host_limit)
                self.assertIsNone(ev["issue"], f"Expected legal design under {host_limit}, got: {ev['issue']}")
                self.assertLessEqual(ev["spent"], host_limit + 0.05)

    def test_strict_budget_raises_itemized_feedback_on_first_attempt(self):
        with self.assertRaisesRegex(ArtError, "超出房主|总消耗"):
            chat_form.compile_blueprint(
                self._bloated_blueprint(),
                "超载星魔",
                room_rules={"skill_point_limit": 200, "free_mode": False},
                strict_budget=True,
                auto_fit=False,
            )

    def test_dynamic_prompt_reflects_host_room_rules(self):
        p120 = chat_form.blueprint_prompt("雷狐", {"skill_point_limit": 120, "free_mode": False})
        p350 = chat_form.blueprint_prompt("雷狐", {"skill_point_limit": 350, "free_mode": False})
        pfree = chat_form.blueprint_prompt("雷狐", {"skill_point_limit": 200, "free_mode": True})
        self.assertIn("120 点", p120)
        self.assertIn("350 点", p350)
        self.assertIn("自由模式", pfree)

    def test_host_balance_tuning_wire_affects_evaluation_and_autofit(self):
        base = chat_form.compile_blueprint(
            self._bloated_blueprint(),
            "超载星魔",
            room_rules={"skill_point_limit": 200, "free_mode": False, "balance_tuning": ""},
            strict_budget=False,
            auto_fit=True,
        )
        # Double damage & HP cost via Host Balance Console wire (indices 0=Health, 7=Damage)
        strict_tuning = "0=2.0;7=2.0"
        tuned = chat_form.compile_blueprint(
            self._bloated_blueprint(),
            "超载星魔",
            room_rules={"skill_point_limit": 200, "free_mode": False, "balance_tuning": strict_tuning},
            strict_budget=False,
            auto_fit=True,
        )
        self.assertIsNone(tuned["budget"]["issue"])
        self.assertLessEqual(tuned["budget"]["spent"], 200.05)
        # Under 2x HP/damage costs, fitted HP + primary damage should be strictly leaner than default
        self.assertLess(
            tuned["design"]["health"] + tuned["skills"][0]["damage"],
            base["design"]["health"] + base["skills"][0]["damage"],
        )

    def test_slightly_over_budget_on_first_attempt_is_auto_fitted_not_leaked(self):
        # Regression test: 200 < spent <= 230 (1.15x) on attempt 0 must auto-fit <= 200, never leak through!
        slightly_over = {
            "name": "岩鼓巨人",
            "subject": "岩鼓巨人",
            "subjectKind": "creature",
            "appearance": "厚重岩石躯干配胸口橙光石鼓的巨人，轮廓清晰。",
            "health": 225,
            "move": 0.94,
            "dodgeCount": 2,
            "dodgeCooldown": 3.2,
            "skills": [
                {
                    "binding": "left_tap",
                    "name": "岩鼓震拳",
                    "kind": "melee",
                    "damage": 26,
                    "cooldown": 1.15,
                    "reach": 2.1,
                    "effects": [{"kind": "slow", "trigger": "hit", "strength": 30, "duration": 1.2}],
                },
                {
                    "binding": "right_tap",
                    "name": "鼓膜裂地",
                    "kind": "field",
                    "fieldAtAim": True,
                    "range": 8.0,
                    "cooldown": 2.4,
                    "effects": [
                        {"kind": "trap", "trigger": "release", "damage": 34, "radius": 1.8, "duration": 12.0},
                        {"kind": "ground", "trigger": "release", "strength": 35, "radius": 2.2, "duration": 2.0},
                    ],
                },
            ],
            "passives": [
                {"trigger": "onKill", "effects": [{"kind": "self_shield", "shield": 30, "duration": 8.0}]},
            ],
        }
        rules = chat_form.normalize_room_rules({
            "skill_point_limit": 200,
            "free_mode": False,
            "balance_tuning": "7=0.9;8=0.9;12=0.8;29=0.7;43=0.7",
        })
        with tempfile.TemporaryDirectory() as folder:
            trace = combat_trace.Trace(Path(folder), "岩鼓巨人", "game")
            calls = []
            def fake_ask(system, user, label, ref):
                calls.append(label)
                return json.dumps(slightly_over, ensure_ascii=False)
            compiled = chat_form._validated_blueprint(
                fake_ask, chat_form.blueprint_prompt("岩鼓巨人", rules), "岩鼓巨人", rules, trace
            )
            self.assertEqual(len(calls), 1)
            self.assertIsNone(compiled["budget"]["issue"])
            self.assertLessEqual(compiled["budget"]["spent"], 200.0)
            self.assertTrue(compiled["budget_notes"])

    def test_anchor_timeout_falls_back_locally_instead_of_failing_run(self):
        demo_sheet = combat_trace.demo_sheet()
        primary = {
            "binding": "right_tap",
            "name": "碎岩投掷",
            "kind": "ranged",
            "actionType": 3,
            "damage": 18.0,
            "shape": "sector",
            "action": "normal",
            "flight": "straight",
            "placement": "body",
            "motion": "举臂投掷岩块",
            "origin": "右手掌心",
            "effect": "岩块拖尾与碎石火花",
            "reach": 9.0,
        }
        subject = {"name": "岩鼓巨人", "kind": "creature", "standalone": False}

        def failing_ask(*_args, **_kwargs):
            raise RuntimeError("调用文字或视觉模型超时。")

        def fake_draw(*_args, **_kwargs):
            return demo_sheet

        with tempfile.TemporaryDirectory() as folder:
            trace = combat_trace.Trace(Path(folder), "岩鼓巨人", "game")
            art = chat_form._generate_art_slot(
                "ranged", primary, subject, demo_sheet, demo_sheet,
                failing_ask, fake_draw, lambda *_: None, trace, demo=False,
            )
            self.assertTrue(art["enabled"])
            self.assertEqual(len(art["anchors"]), 5)
            for pt in art["anchors"]:
                self.assertGreaterEqual(pt["x"], 0.0)
                self.assertLessEqual(pt["x"], 1.0)
                self.assertGreaterEqual(pt["y"], 0.0)
                self.assertLessEqual(pt["y"], 1.0)

    def test_appearance_strips_ground_tile_hallucinations(self):
        prompt = chat_form.blueprint_prompt("小魔女", {"skill_point_limit": 200, "free_mode": False})
        self.assertNotIn("游戏地板为深靛蓝月夜地砖", prompt)
        raw = {
            "name": "小魔女",
            "subject": "小魔女",
            "subjectKind": "person",
            "appearance": "深靛蓝月夜地砖上，小魔女戴宽檐尖帽，紫黑斗篷配暖黄星灯短杖，轮廓清晰。",
            "health": 190,
            "move": 1.05,
            "skills": [],
            "passives": [],
        }
        compiled = chat_form.compile_blueprint(raw, "小魔女")
        self.assertNotIn("地砖", compiled["appearance"])
        self.assertNotIn("地板", compiled["appearance"])
        self.assertIn("小魔女戴宽檐尖帽", compiled["appearance"])


if __name__ == "__main__":
    unittest.main()
