import unittest

import raid_ai
import workshop_budget


class RaidAiTests(unittest.TestCase):
    def test_hero_initial_single_slot_budget_115(self):
        res = raid_ai.hero_evolve({
            "prompt": "冰霜锁链冲刺斩击",
            "mode": "initial",
            "current_design": None,
            "allowed_bindings": ["left_tap"],
            "allow_passive": False,
            "skill_point_limit": 115,
        })
        self.assertEqual(res["status"], "ok")
        self.assertLessEqual(res["spent_points"], 115.0)
        self.assertIsNone(res["issue"])
        design = res["workshop_design"]
        skills, passives = workshop_budget._resolve_design(design)
        self.assertIsNotNone(skills[0])  # left_tap
        self.assertIsNone(skills[1])     # left_hold locked
        self.assertIsNone(skills[2])     # right_tap locked
        self.assertIsNone(skills[3])     # right_hold locked
        self.assertEqual(len(passives), 0)

    def test_hero_unlock_slot_preserves_existing_slot(self):
        # Round 1: initial left_tap
        r1 = raid_ai.hero_evolve({
            "prompt": "火焰重斩",
            "mode": "initial",
            "current_design": None,
            "allowed_bindings": ["left_tap"],
            "allow_passive": False,
            "skill_point_limit": 115,
        })
        base = r1["workshop_design"]
        base["name"] = "烈焰勇者"
        base_skills, _ = workshop_budget._resolve_design(base)
        base_left_name = base_skills[0]["name"]

        # Blessing 1: unlock right_tap with 160 points
        r2 = raid_ai.hero_evolve({
            "prompt": "右键发射沉默破魔飞弹",
            "mode": "unlock_slot",
            "current_design": base,
            "allowed_bindings": ["left_tap", "right_tap"],
            "allow_passive": False,
            "skill_point_limit": 160,
        })
        self.assertEqual(r2["status"], "ok")
        self.assertLessEqual(r2["spent_points"], 160.0)
        self.assertIsNone(r2["issue"])
        evolved = r2["workshop_design"]
        self.assertEqual(evolved["name"], "烈焰勇者")
        skills, passives = workshop_budget._resolve_design(evolved)
        self.assertIsNotNone(skills[0])
        self.assertEqual(skills[0]["name"], base_left_name)
        self.assertIsNotNone(skills[2])  # right_tap unlocked
        self.assertIsNone(skills[1])
        self.assertIsNone(skills[3])
        self.assertEqual(len(passives), 0)

    def test_hero_blessing_allows_passive_at_tier_3(self):
        res = raid_ai.hero_evolve({
            "prompt": "折光反弹与荆棘反伤重装勇者",
            "mode": "initial",
            "current_design": None,
            "allowed_bindings": ["left_tap", "right_tap", "left_hold"],
            "allow_passive": True,
            "skill_point_limit": 215,
        })
        self.assertEqual(res["status"], "ok")
        self.assertLessEqual(res["spent_points"], 215.0)
        self.assertIsNone(res["issue"])
        _, passives = workshop_budget._resolve_design(res["workshop_design"])
        self.assertGreaterEqual(len(passives), 1)

    def test_boss_summon_minion_and_elite(self):
        minion = raid_ai.boss_summon({
            "prompt": "会隐身偷袭挂减速毒刃的刺客小鬼",
            "tier": "minion",
            "skill_point_limit": 130,
            "max_slots": 1,
        })
        self.assertEqual(minion["status"], "ok")
        self.assertEqual(minion["body_scale"], 1.0)
        self.assertLessEqual(minion["spent_points"], 130.0)
        self.assertIsNone(minion["issue"])
        m_skills, m_passives = workshop_budget._resolve_design(minion["workshop_design"])
        self.assertEqual(sum(1 for s in m_skills if s is not None), 1)
        self.assertEqual(len(m_passives), 0)

        elite = raid_ai.boss_summon({
            "prompt": "全身带荆棘反伤护甲、出场嘲讽周围勇者并释放沉默冲击波的重装石像鬼",
            "tier": "elite",
            "skill_point_limit": 420,
            "max_slots": 4,
        })
        self.assertEqual(elite["status"], "ok")
        self.assertEqual(elite["body_scale"], 1.45)
        self.assertLessEqual(elite["spent_points"], 420.0)
        self.assertIsNone(elite["issue"])
        self.assertTrue(elite["tint_hex"].startswith("#"))
        self.assertTrue(len(elite["spawn_bark"]) > 0)

    def test_boss_calamity_mapping(self):
        cal = raid_ai.boss_calamity({"prompt": "全屏毁灭冰封落冰锥持续3轮"})
        self.assertEqual(cal["status"], "ok")
        self.assertIn(cal["field_kind"], raid_ai.CALAMITY_FIELDS)
        self.assertIn(cal["status_kind"], raid_ai.CALAMITY_STATUSES)
        self.assertGreaterEqual(cal["duration_rounds"], 1)
        self.assertLessEqual(cal["duration_rounds"], 3)
        self.assertGreaterEqual(cal["casts_per_round"], 1)
        self.assertLessEqual(cal["casts_per_round"], 6)
        self.assertGreaterEqual(cal["mana_cost"], 2)
        self.assertLessEqual(cal["mana_cost"], 10)
        self.assertTrue(len(cal["calamity_name"]) > 0)

        light = raid_ai.boss_calamity({"prompt": "小型微弱减速地面1轮"})
        self.assertLess(light["mana_cost"], cal["mana_cost"])

    def test_unified_boss_spell_routes_all_three_types(self):
        s_summon = raid_ai.boss_spell({"prompt": "召唤一只会潜行挂霜寒的暗影刺客小怪", "hero_count": 2})
        self.assertEqual(s_summon["spell_type"], "summon")
        self.assertIsNotNone(s_summon["workshop_design"])
        self.assertGreaterEqual(s_summon["mana_cost"], 2)

        s_swarm = raid_ai.boss_spell({"prompt": "召唤白盒杂兵潮", "hero_count": 2})
        self.assertEqual(s_swarm["spell_type"], "summon")
        self.assertTrue(s_swarm["whitebox_wave"])
        self.assertEqual(s_swarm["mana_cost"], 2)

        s_cal = raid_ai.boss_spell({"prompt": "全屏毁灭冰封风暴持续3轮", "hero_count": 1})
        self.assertEqual(s_cal["spell_type"], "calamity")
        self.assertIn("calamity", s_cal)
        self.assertGreaterEqual(s_cal["mana_cost"], 5)

        s_curse = raid_ai.boss_spell({"prompt": "诅咒勇者禁止治疗并施加沉默和血税", "hero_count": 2})
        self.assertEqual(s_curse["spell_type"], "curse")
        self.assertTrue(s_curse["curse"]["forbid_health_drops"])
        self.assertTrue(s_curse["curse"]["blood_tax"])
        self.assertGreaterEqual(s_curse["mana_cost"], 4)

    def test_new_atomic_mechanics_budget_pricing(self):
        res = raid_ai.hero_evolve({
            "prompt": "用锁链栓住敌人并施加沉默、霜寒和破魔驱散",
            "mode": "initial",
            "allowed_bindings": ["left_tap"],
            "allow_passive": False,
            "skill_point_limit": 160,
        })
        ev = workshop_budget.evaluate_design(res["workshop_design"], limit=160)
        self.assertLessEqual(ev["spent"], 160.0)
        self.assertIsNone(ev["issue"])
        skills, _ = workshop_budget._resolve_design(res["workshop_design"])
        kinds = {e["kind"] for e in skills[0]["effects"]}
        self.assertTrue(kinds & {"tether", "silence", "chill", "purge"})

    def test_server_raid_text_completion_uses_planner_adapter(self):
        import io
        import json
        from unittest import mock
        import server

        captured = {}

        class FakeResponse:
            def __init__(self, body_dict):
                self._stream = io.BytesIO(json.dumps(body_dict).encode("utf-8"))

            def read(self, n=-1):
                return self._stream.read(n)

            def __enter__(self):
                return self

            def __exit__(self, *args):
                return False

        def fake_urlopen(req, timeout=0):
            captured["url"] = req.full_url
            captured["timeout"] = timeout
            captured["payload"] = json.loads(req.data.decode("utf-8"))
            return FakeResponse({"choices": [{"message": {"content": '{"spell_type":"curse","summon_tier":"minion"}'}}]})

        settings = server.configuration({
            "planner_protocol": "openai",
            "planner_api_url": "https://api.example.com/v1",
            "planner_api_key": "sk-test-planner",
            "review_model": "gpt-4o-mini",
        })
        with mock.patch.object(server.urllib.request, "urlopen", side_effect=fake_urlopen):
            text = server._raid_text_completion(settings, [{"role": "user", "content": "沉默诅咒"}])
        self.assertEqual(json.loads(text)["spell_type"], "curse")
        self.assertEqual(captured["url"], "https://api.example.com/v1/chat/completions")
        self.assertEqual(captured["payload"]["model"], "gpt-4o-mini")
        self.assertEqual(captured["timeout"], 18)

    def test_pricing_golden_vectors_match_csharp_raid_rules(self):
        # Golden table mirrored verbatim in AIService/combat_sim/RaidRulesTests.cs
        calamity_cases = [
            # (field_kind, status_kind, duration_rounds, casts_per_round, radius, damage, expected_cost)
            ("ground", "none", 1, 1, 1.8, 12.0, 2),
            ("pulse", "slow", 1, 2, 2.0, 14.0, 2),
            ("blast", "burn", 2, 3, 2.8, 22.0, 6),
            ("moving", "freeze", 3, 5, 4.4, 32.0, 10),
            ("pull", "conductive", 1, 2, 4.0, 14.0, 4),
            ("wave", "silence", 2, 4, 3.4, 26.0, 8),
        ]
        for fk, sk, dur, casts, rad, dmg, expected in calamity_cases:
            got = raid_ai._price_calamity(fk, sk, dur, casts, rad, dmg)
            self.assertEqual(got, expected, f"calamity {(fk, sk, dur, casts, rad, dmg)} -> {got} != {expected}")

        curse_cases = [
            # (primary, secondary, duration, forbid_health, blood_tax, expected_cost)
            ("slow", "none", 6.0, False, False, 3),
            ("cripple", "slow", 10.0, False, False, 4),
            ("poison", "slow", 10.0, True, False, 5),
            ("bomb", "none", 6.0, False, False, 4),
            ("soul_link", "none", 10.0, False, False, 5),
            ("vulnerable", "none", 10.0, False, True, 5),
            ("freeze", "silence", 10.0, True, True, 8),
        ]
        for p, s, dur, fh, bt, expected in curse_cases:
            got = raid_ai._price_curse(p, s, dur, fh, bt)
            self.assertEqual(got, expected, f"curse {(p, s, dur, fh, bt)} -> {got} != {expected}")

        summon_cases = [
            (False, 90.0, 3),
            (False, 105.0, 3),
            (False, 105.1, 4),
            (True, 340.0, 7),
            (True, 340.1, 8),
        ]
        for elite, spent, expected in summon_cases:
            self.assertEqual(raid_ai._price_summon(elite, spent), expected)

        limit_cases = [
            (False, 1, 130),
            (False, 8, 130),
            (True, 1, 420),
            (True, 2, 480),
            (True, 3, 540),
            (True, 4, 600),
            (True, 8, 600),
        ]
        for elite, n, expected in limit_cases:
            self.assertEqual(raid_ai.summon_point_limit(elite, n), expected)

    def test_boss_spell_scaling_hero_count_1_to_8(self):
        for n in range(1, 9):
            elite_res = raid_ai.boss_spell({"prompt": "召唤重装荆棘灾厄精英领主", "hero_count": n})
            expected_limit = min(600, 360 + 60 * n)
            self.assertEqual(elite_res["spell_type"], "summon")
            self.assertTrue(elite_res["elite"])
            self.assertEqual(elite_res["limit"], expected_limit)
            self.assertLessEqual(elite_res["spent_points"], expected_limit)
            self.assertIn(elite_res["mana_cost"], (7, 8))

            minion_res = raid_ai.boss_spell({"prompt": "召唤暗影毒刃刺客小怪", "hero_count": n})
            self.assertEqual(minion_res["spell_type"], "summon")
            self.assertFalse(minion_res["elite"])
            self.assertEqual(minion_res["limit"], 130)
            self.assertLessEqual(minion_res["spent_points"], 130.0)
            self.assertIn(minion_res["mana_cost"], (3, 4))

    def test_compile_boss_curse_offline_keywords_and_pricing(self):
        cases = [
            ("重力泥沼封闪减速", "cripple", "slow", False, False),
            ("腐败禁疗诅咒", "poison", "slow", True, False),
            ("魔女施法血税献祭", "vulnerable", "none", False, True),
            ("定时炸弹猜忌诅咒", "bomb", "none", False, False),
            ("灵魂链接连坐分担", "soul_link", "none", False, False),
            ("孤立凝滞金身", "stasis", "none", False, False),
            ("沉默禁魔与致盲", "silence", "blind", False, False),
            ("疫病瘟疫传染", "contagion", "poison", False, False),
        ]
        for prompt, exp_p, exp_s, exp_fh, exp_bt in cases:
            res = raid_ai._compile_boss_curse(prompt, ask_llm=None)
            self.assertEqual(res["primary_status"], exp_p, prompt)
            self.assertEqual(res["secondary_status"], exp_s, prompt)
            self.assertEqual(res["forbid_health_drops"], exp_fh, prompt)
            self.assertEqual(res["blood_tax"], exp_bt, prompt)
            expected_cost = raid_ai._price_curse(exp_p, exp_s, res["duration"], exp_fh, exp_bt)
            self.assertEqual(res["mana_cost"], expected_cost, prompt)

    def test_boss_plan_respects_mana_and_counters_healers(self):
        res = raid_ai.boss_plan({
            "hero_summaries": ["左轻:圣光治愈脉冲[治疗、净化]"],
            "boss_mana": 8,
            "hero_count": 3,
            "round": 2,
            "personality": "control",
        })
        self.assertEqual(res["status"], "ok")
        self.assertGreaterEqual(len(res["spells"]), 1)
        self.assertLessEqual(len(res["spells"]), 3)
        self.assertLessEqual(res["total_mana"], 8)
        self.assertTrue(any(
            sp["spell_type"] == "curse" and sp["curse"].get("forbid_health_drops")
            for sp in res["spells"]
        ))

        low = raid_ai.boss_plan({"hero_summaries": [], "boss_mana": 1, "hero_count": 1})
        self.assertEqual(low["spells"], [])
        self.assertEqual(low["total_mana"], 0)

    def test_llm_ranged_and_melee_explosion_quirks_preserved_on_single_slot(self):
        # Regression: LLM omitting binding on ranged skill or using melee explosion/charge on left_tap must NOT prune to empty or 400!
        def fake_ranged_llm(_messages):
            return '''<think>先思考</think>{"name":"星辉射手","appearance":"短描述","skills":[{"name":"寒星追踪箭","type":"projectile","flight":"homing","damage":18,"cooldown":1.0,"effects":[{"kind":"chill","strength":0.3,"duration":2.5}]}],"passives":[]}'''

        r1 = raid_ai.hero_evolve({
            "prompt": "追踪寒冰弓箭",
            "mode": "initial",
            "allowed_bindings": ["left_tap"],
            "allow_passive": False,
            "skill_point_limit": 115,
        }, ask_llm=fake_ranged_llm)
        self.assertEqual(r1["ai_source"], "llm")
        skills1, _ = workshop_budget._resolve_design(r1["workshop_design"])
        self.assertIsNotNone(skills1[0])
        self.assertIsNotNone(skills1[0]["flight"])  # Ranged kept on left_tap!

        def fake_explosive_melee_llm(_messages):
            return '''{"name":"炎武者","appearance":"短","skills":[{"binding":"right_tap","name":"炎爆蓄力斩","type":"slash","meleeAction":"charge","damage":26,"cooldown":1.1,"effects":[{"kind":"blast","damage":18,"radius":2.0},{"kind":"burn","damage":4,"interval":0.5,"duration":2.0}]}],"passives":[]}'''

        r2 = raid_ai.hero_evolve({
            "prompt": "炎爆重斩",
            "mode": "initial",
            "allowed_bindings": ["left_tap"],
            "allow_passive": False,
            "skill_point_limit": 115,
        }, ask_llm=fake_explosive_melee_llm)
        self.assertEqual(r2["ai_source"], "llm")
        skills2, _ = workshop_budget._resolve_design(r2["workshop_design"])
        self.assertIsNotNone(skills2[0])
        eff_kinds = {e["kind"] for e in skills2[0]["effects"]}
        self.assertIn("wave", eff_kinds)
        self.assertIn("burn", eff_kinds)

    def test_fallback_recognizes_diverse_archetypes_instead_of_single_default(self):
        heal_res = raid_ai.hero_evolve({
            "prompt": "圣光治愈脉冲为队友回血并净化",
            "mode": "initial",
            "allowed_bindings": ["left_tap"],
            "allow_passive": False,
            "skill_point_limit": 115,
        })
        h_skills, _ = workshop_budget._resolve_design(heal_res["workshop_design"])
        self.assertTrue(h_skills[0]["utility"])
        self.assertIn("heal", {e["kind"] for e in h_skills[0]["effects"]})

        field_res = raid_ai.hero_evolve({
            "prompt": "黑洞引力结界法阵",
            "mode": "initial",
            "allowed_bindings": ["left_tap"],
            "allow_passive": False,
            "skill_point_limit": 115,
        })
        f_skills, _ = workshop_budget._resolve_design(field_res["workshop_design"])
        self.assertTrue(f_skills[0]["field_only"])

        boomerang_res = raid_ai.hero_evolve({
            "prompt": "发射剧毒回旋飞轮",
            "mode": "initial",
            "allowed_bindings": ["left_tap"],
            "allow_passive": False,
            "skill_point_limit": 115,
        })
        b_skills, _ = workshop_budget._resolve_design(boomerang_res["workshop_design"])
        self.assertEqual(b_skills[0]["flight"], "return")

    def test_server_raid_text_completion_retries_without_json_mode_on_400_and_strips_think(self):
        import io
        import json
        import urllib.error
        from unittest import mock
        import server

        calls = []

        class FakeResponse:
            def __init__(self, body_dict):
                self._stream = io.BytesIO(json.dumps(body_dict).encode("utf-8"))

            def read(self, n=-1):
                return self._stream.read(n)

            def __enter__(self):
                return self

            def __exit__(self, *args):
                return False

        def fake_urlopen(req, timeout=0):
            payload = json.loads(req.data.decode("utf-8"))
            calls.append(payload)
            if "response_format" in payload:
                raise urllib.error.HTTPError(req.full_url, 400, "Bad Request", {}, io.BytesIO(b'{"error":"json_object unsupported"}'))
            return FakeResponse({"choices": [{"message": {"content": '<think>reasoning</think>{"spell_type":"summon","summon_tier":"elite"}'}}]})

        settings = server.configuration({
            "planner_protocol": "openai",
            "planner_api_url": "https://relay.example.com/v1",
            "planner_api_key": "sk-test-planner",
            "review_model": "deepseek-r1",
        })
        with mock.patch.object(server.urllib.request, "urlopen", side_effect=fake_urlopen):
            text = server._raid_text_completion(settings, [{"role": "user", "content": "召唤石像鬼"}])
        self.assertEqual(len(calls), 2)
        self.assertNotIn("response_format", calls[1])
        self.assertEqual(json.loads(text)["summon_tier"], "elite")


if __name__ == "__main__":
    unittest.main()
