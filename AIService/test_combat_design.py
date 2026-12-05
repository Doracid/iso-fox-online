import json
import copy
import io
import struct
import tempfile
from pathlib import Path
from unittest.mock import Mock, patch
from PIL import Image
import unittest

import combat_design
import combat_form
import combat_trace
from drawn_animation import ArtError


def blast(trigger="impact", **overrides):
    return {"kind": "blast", "trigger": trigger, "radius": 2.2, "damage": 12, **overrides}


class EffectNormalizationTests(unittest.TestCase):
    def test_conditional_duplicate_keeps_base_in_either_order(self):
        base = blast()
        conditional = blast(condition="marked", radius=4, damage=10)
        for entries in ([base, conditional], [conditional, base]):
            with self.subTest(entries=entries):
                notes = []
                effects = combat_design.validate_effects({"effects": entries}, True, notes=notes)
                self.assertEqual(effects, [base])
                self.assertTrue(any("条件分支" in note for note in notes))
                self.assertIn("condition", conditional)

    def test_repeated_effect_uses_first_valid_base(self):
        slow = {"kind": "slow", "trigger": "hit", "duration": 1, "strength": .3}
        entries = [dict(slow, strength=3), slow, slow, dict(slow, duration=4)]
        self.assertEqual(combat_design.validate_effects({"effects": entries}, False), [slow])

    def test_same_effect_on_different_triggers_is_preserved(self):
        release, impact = blast(trigger="release"), blast()
        distinct = {"kind": "slow", "trigger": "hit", "duration": 1, "strength": .3}
        self.assertEqual(
            combat_design.validate_effects({"effects": [release, release, impact, distinct]}, True),
            [release, impact, distinct],
        )

    def test_melee_field_impact_alias_is_deduplicated(self):
        release = {"kind": "ground", "trigger": "release", "duration": 2, "radius": 1, "strength": .3}
        impact = dict(release, trigger="impact")
        self.assertEqual(combat_design.validate_effects({"effects": [impact, release]}, False), [release])

    def test_condition_cannot_become_unconditional(self):
        with self.assertRaisesRegex(ArtError, "condition"):
            combat_design.validate_effects({"effects": [blast(condition="marked")]}, True)

    def test_free_room_preserves_more_than_three_effects(self):
        entries = [blast(trigger) for trigger in ("impact", "release", "hit")]
        entries.append({"kind": "cleanse", "trigger": "release"})
        self.assertEqual(combat_design.validate_effects({"effects": entries}, True), entries)

    def test_ally_shield_remains_an_ally_hit(self):
        shield = {"kind": "shield", "trigger": "hit", "target": "ally", "duration": 3, "strength": 20}
        self.assertEqual(combat_design.validate_effects({"effects": [shield, shield]}, True), [shield])

    def test_brief_collapses_repeated_mechanisms(self):
        brief = json.loads(combat_trace.demo_answer("AI 补全角色描述"))
        brief["ranged"]["effects"] = ["poison", "poison", "slow"]
        prepared = combat_design.validate_brief(brief, "深紫色豆荚射手", combat_form.BALANCE)
        self.assertEqual(prepared["ranged"]["effects"], ["poison", "slow"])


class SubjectTests(unittest.TestCase):
    def vehicle_brief(self):
        brief = json.loads(combat_trace.demo_answer("AI 补全角色描述"))
        brief.update(subject="摩托车", subjectKind="object", appearance="深灰车架、宽轮胎和橙色整流罩，没有骑手")
        brief["melee"]["description"] = "车身侧倾，用车头撞击"
        brief["ranged"]["description"] = "后轮甩出一枚灼热的橡胶碎片"
        return brief

    def test_vehicle_wording_keeps_same_standalone_subject(self):
        for original in ("摩托车", "一个摩托车", "一辆摩托车", "一辆摩托车，不要骑手"):
            with self.subTest(original=original):
                result = combat_design.validate_brief(self.vehicle_brief(), original, combat_form.BALANCE)
                self.assertEqual(result["subject"], {"name": "摩托车", "kind": "object", "standalone": True})

    def test_bare_vehicle_cannot_become_a_rider(self):
        brief = self.vehicle_brief()
        brief["subjectKind"] = "person"
        with self.assertRaisesRegex(ArtError, "载具名称"):
            combat_design.validate_brief(brief, "一辆摩托车", combat_form.BALANCE)
        brief = self.vehicle_brief()
        brief["appearance"] = "摩托车手戴全盔与护目镜"
        with self.assertRaisesRegex(ArtError, "删除新增"):
            combat_design.validate_brief(brief, "一辆摩托车", combat_form.BALANCE)
        brief = self.vehicle_brief()
        brief["melee"]["description"] = "骑手挥棍横扫"
        with self.assertRaisesRegex(ArtError, "删除新增"):
            combat_design.validate_brief(brief, "一辆摩托车", combat_form.BALANCE)

    def test_authored_rider_is_preserved(self):
        text = "一辆摩托车，载着一位戴头盔的骑手"
        brief = self.vehicle_brief()
        brief.update(subject=text, subjectKind="composite", appearance="摩托车和身穿皮衣的骑手")
        result = combat_design.validate_brief(brief, text, combat_form.BALANCE)
        self.assertFalse(result["subject"]["standalone"])


class FreeRoomTests(unittest.TestCase):
    def plan(self):
        return {"health": 1000, "move": 10, "balanceReason": "按玩家要求保留极端参数",
                "melee": {"enabled": True, "name": "鹰爪", "motion": "挥爪", "effect": "金色爪痕",
                          "origin": "爪尖", "windup": 0, "active": .01, "recovery": 0,
                          "cooldown": .01, "damage": 100000, "shape": "sector", "reach": 20,
                          "action": "dash", "dashDistance": 30, "effects": []},
                "ranged": {"enabled": False}}

    def validate(self, plan, original=""):
        return combat_form.validate_plan(plan, {"role": "tank", "style": "burst", "tagReason": "测试"}, original)

    def test_thousand_health_eagle_keeps_extreme_stats(self):
        result = self.validate(self.plan(), "1000血的老鹰，左键伤害100000")
        self.assertEqual((result["health"], result["move"], result["melee"]["damage"],
                          result["melee"]["reach"], result["melee"]["dashDistance"]),
                         (1000, 10, 100000, 20, 30))

    def test_explicit_values_cannot_be_silently_balanced(self):
        for description in ("2000血的老鹰", "生命值为1万的老鹰", "老鹰，左键伤害1亿"):
            with self.subTest(description=description), self.assertRaises(ArtError):
                self.validate(self.plan(), description)

    def test_high_periodic_damage_and_long_control(self):
        effects = [{"kind": "burn", "trigger": "hit", "duration": 60, "interval": .01, "damage": 10000},
                   {"kind": "root", "trigger": "hit", "duration": 120},
                   {"kind": "shield", "trigger": "release", "duration": 600, "strength": 1000000},
                   {"kind": "wave", "trigger": "release", "duration": 30, "radius": 100, "damage": 100000}]
        plan = self.plan()
        plan["melee"]["effects"] = copy.deepcopy(effects)
        self.assertEqual(self.validate(plan)["melee"]["effects"], effects)

    def test_large_burst_keeps_requested_timing(self):
        plan = self.plan()
        plan["ranged"] = {**plan["melee"], "speed": 500, "radius": 4, "limitedRange": True,
                          "distance": 200, "burstCount": 100, "burstInterval": .01, "windup": 5,
                          "active": 2, "recovery": 4, "cooldown": 60}
        result = self.validate(plan)["ranged"]
        self.assertEqual([result[field] for field in ("burstCount", "burstInterval", "windup", "active", "recovery")],
                         [100, .01, 5, 2, 4])

    def test_harmless_immobile_form_is_allowed(self):
        plan = self.plan()
        plan.update(move=0, melee={"enabled": False})
        self.assertFalse(self.validate(plan)["melee"]["enabled"])

    def test_invalid_numbers_are_rejected(self):
        for field, value in (("health", float("nan")), ("health", float("inf")),
                             ("health", 0), ("move", -1), ("health", 1e100)):
            plan = self.plan()
            plan[field] = value
            with self.subTest(field=field, value=value), self.assertRaises(ArtError):
                self.validate(plan)
        plan = self.plan()
        plan["melee"]["effects"] = [{"kind": "burn", "trigger": "hit", "duration": 5,
                                      "damage": 10000, "interval": 0}]
        with self.assertRaises(ArtError):
            self.validate(plan)

    def test_full_generation_packs_requested_health_without_balance_gate(self):
        plan = self.plan()
        plan["melee"] = {"enabled": False}
        atlas = io.BytesIO()
        Image.new("RGBA", (312, 260)).save(atlas, "PNG")
        unused = Mock(side_effect=AssertionError("Unexpected model or balance call"))
        with tempfile.TemporaryDirectory() as folder, patch.object(combat_form.combat_acceptance, "review", unused):
            trace = combat_trace.Trace(Path(folder), "1000血的老鹰", "test")
            png = combat_form.generate("1000血的老鹰", unused, unused,
                                       lambda *_: (atlas.getvalue(), None), lambda *_: None, trace,
                                       tags={"role": "tank", "style": "burst", "tagReason": "测试"},
                                       saved_plan=plan)
            position = png.index(b"fcMb")
            length = struct.unpack(">I", png[position - 4:position])[0]
            embedded = json.loads(png[position + 4:position + 4 + length])
            self.assertEqual(embedded["health"], 1000)
            self.assertEqual(embedded["move"], 10)
            unused.assert_not_called()


class ShieldHealthRequestTests(unittest.TestCase):
    def test_character_hp_is_distinct_from_shield_capacity(self):
        descriptions = (
            "一个2000血量的护盾创造者，可以给自己和队友创造100血量的护盾，CD很快",
            "2000血的角色，护盾血量100",
            "生命值2000，护盾生命值100",
            "health:2000，护盾HP:100",
            "角色HP2000，100HP的护盾",
            "2000血量的角色创造100血量的护盾",
            "2000血量的角色创造100血量的护盾持续5秒",
            "100血量的护盾，角色生命值2000",
            "生命值为1万的角色，创造100血量的屏障",
            "生命值2000，右键恢复100血量",
        )
        for description in descriptions:
            expected = 10000 if "1万" in description else 2000
            with self.subTest(description=description):
                combat_form.check_requested_numbers({"health": expected}, description)
                with self.assertRaises(ArtError):
                    combat_form.check_requested_numbers({"health": 100}, description)

    def test_shield_only_does_not_impose_character_health(self):
        for description in ("创造100血量的护盾", "护盾血量100", "护盾HP:100",
                            "给予100血量的屏障", "治疗100血量"):
            with self.subTest(description=description):
                combat_form.check_requested_numbers({"health": 250}, description)

    def test_shield_character_and_later_character_revision_are_kept(self):
        for description in ("2000血量的护盾创造者", "护盾创造者，血量2000",
                            "角色血量100，改成2000血量，护盾血量100"):
            with self.subTest(description=description):
                combat_form.check_requested_numbers({"health": 2000}, description)
                with self.assertRaises(ArtError):
                    combat_form.check_requested_numbers({"health": 100}, description)

    def test_both_shield_targets_keep_distinct_triggers_and_amounts(self):
        plan = FreeRoomTests().plan()
        plan["health"] = 2000
        plan["melee"]["effects"] = [
            {"kind": "shield", "trigger": "release", "target": "self", "duration": 5, "strength": 100}]
        plan["ranged"] = {**plan["melee"], "speed": 8, "radius": .3, "damage": 0, "flight": "straight",
                          "effects": [{"kind": "shield", "trigger": "hit", "target": "ally", "duration": 5, "strength": 100}]}
        result = FreeRoomTests().validate(plan,
            "一个2000血量的护盾创造者，可以给自己和队友创造100血量的护盾，CD很快")
        self.assertEqual(result["health"], 2000)
        self.assertEqual(result["melee"]["effects"][0],
                         {"kind": "shield", "trigger": "release", "duration": 5, "strength": 100})
        self.assertEqual(result["ranged"]["effects"][0], plan["ranged"]["effects"][0])
        plan["melee"]["effects"][0]["trigger"] = "hit"
        with self.assertRaisesRegex(ArtError, "必须为 release"):
            FreeRoomTests().validate(plan)


class TrackingTests(unittest.TestCase):
    plan = FreeRoomTests.plan
    validate = FreeRoomTests.validate
    def ranged_plan(self, **changes):
        plan = self.plan()
        plan["ranged"] = {**plan["melee"], "flight": "straight", "speed": 40, "radius": .1, **changes}
        return plan

    def test_tracking_sniper_can_keep_piercing(self):
        profile = self.validate(self.ranged_plan(tracking=True, flight="pierce", trackingTurnSpeed=1440))
        combat_form.check_requested_mechanics(profile, "发射追踪子弹的狙击手")
        self.assertEqual(profile["ranged"]["flight"], "pierce")
        self.assertEqual(profile["ranged"]["trackingTarget"], "enemy")
        self.assertEqual(profile["ranged"]["trackingTurnSpeed"], 1440)

    def test_ally_shield_automatically_uses_ally_tracking(self):
        profile = self.validate(self.ranged_plan(tracking=True, effects=[
            {"kind": "shield", "trigger": "hit", "target": "ally", "duration": 30, "strength": 1000}]))
        combat_form.check_requested_mechanics(profile, "追踪队友并给队友加护盾")
        self.assertEqual(profile["ranged"]["trackingTarget"], "ally")

    def test_tracking_remains_opt_in_and_legacy_is_supported(self):
        self.assertNotIn("tracking", self.validate(self.ranged_plan())["ranged"])
        self.assertTrue(self.validate(self.ranged_plan(flight="homing"))["ranged"]["tracking"])

    def test_enemy_tracking_defaults_are_weaker_than_friendly_support(self):
        enemy = combat_design.tracking_config({"tracking": True})
        ally = combat_design.tracking_config({"tracking": True}, ally_shield=True)
        self.assertEqual(enemy["trackingTurnSpeed"], 120)
        self.assertEqual(ally["trackingTurnSpeed"], 720)
        self.assertEqual(combat_design.tracking_config({"tracking": True, "trackingTurnSpeed": 2000})["trackingTurnSpeed"], 2000)

    def test_requested_tracking_and_disabled_tracking_are_checked(self):
        regular = self.validate(self.ranged_plan())
        with self.assertRaisesRegex(ArtError, "追踪"):
            combat_form.check_requested_mechanics(regular, "右键发射追踪弹")
        tracking = self.validate(self.ranged_plan(tracking=True))
        for description in ("右键不要追踪", "右键不追踪", "右键关闭追踪"):
            with self.subTest(description=description), self.assertRaisesRegex(ArtError, "关闭追踪"):
                combat_form.check_requested_mechanics(tracking, description)
        self.assertIsNone(combat_form.requests_tracking("左键普通挥击，追踪斩击"))
        self.assertIsNone(combat_form.requests_tracking("右键回程追踪施法者"))

    def test_invalid_tracking_configuration_is_rejected(self):
        for changes in ({"tracking": "true"}, {"tracking": True, "trackingTarget": "ally"},
                        {"tracking": True, "trackingTarget": "any"},
                        {"tracking": True, "trackingTurnSpeed": float("nan")},
                        {"tracking": True, "flight": "return"}, {"tracking": True, "aimedImpact": True}):
            with self.subTest(changes=changes), self.assertRaises(ArtError):
                self.validate(self.ranged_plan(**changes))

    def test_brief_preserves_tracking_settings(self):
        brief = json.loads(combat_trace.demo_answer("AI 补全角色描述"))
        brief["ranged"].update(tracking=True, trackingTarget="ally", shieldTarget="ally", effects=["shield"])
        prepared = combat_design.validate_brief(brief, "深紫色豆荚射手，追踪队友的护盾弹", combat_form.BALANCE)
        self.assertTrue(prepared["ranged"]["tracking"])
        self.assertIn("trackingTarget:ally", prepared["description"])


class CombatTuningTests(unittest.TestCase):
    def test_dash_miss_shortens_travel_and_leaves_passing_slot_alone(self):
        profile = {"melee": {"action": "dash"}, "ranged": {"damage": 8}}
        report = {"失败槽位": ["melee"],
                  "主场景": {"melee": {"stationary": {"distance": 1.15, "contactRate": 0}}}}
        self.assertEqual(combat_form.tune_skill_values(profile, report, "史莱姆，左键突进造成 12 点伤害"),
                         {"melee": {"dashDistance": .575}})
        self.assertEqual(combat_form.tune_skill_values(profile, report, "史莱姆，左键突进 1.8 格"), {})
        self.assertEqual(profile, {"melee": {"action": "dash"}, "ranged": {"damage": 8}})

    def test_mobile_projectile_miss_tunes_projectile_geometry(self):
        profile = {"ranged": {"radius": .2, "speed": 40, "damage": 10}}
        report = {"失败槽位": ["ranged"], "主场景": {"ranged": {
            "stationary": {"contactRate": 1}, "strafe": {"contactRate": .4}, "retreat": {"contactRate": .8},
        }}}
        self.assertEqual(combat_form.tune_skill_values(profile, report, "右键弹速 40 格每秒"),
                         {"ranged": {"radius": .25}})


class UpdatedPromptAndMechanicsTests(unittest.TestCase):
    def test_negated_melee_explosion_phrase_is_allowed_while_real_explosion_is_rejected(self):
        brief = json.loads(combat_trace.demo_answer("AI 补全角色描述"))
        brief.update(subject="岩鼓巨人", subjectKind="creature",
                     appearance="由层叠灰岩构成的巨人，胸口嵌一面圆形石鼓")
        brief["melee"]["description"] = "巨人挥动石臂砸向地面，在落点激起一圈非爆炸震波，对命中敌人施加减速。"
        brief["melee"]["effects"] = ["slow"]
        prepared = combat_design.validate_brief(brief, "岩鼓巨人", combat_form.BALANCE)
        self.assertTrue(prepared["melee"]["enabled"])

        brief["melee"]["description"] = "巨人挥拳引发剧烈爆炸。"
        with self.assertRaisesRegex(ArtError, "爆炸只用于远程"):
            combat_design.validate_brief(brief, "岩鼓巨人", combat_form.BALANCE)

    def test_modern_32_effects_and_triggers_validate(self):
        plan = FreeRoomTests().plan()
        plan["melee"]["effects"] = [
            {"kind": "blink", "trigger": "release", "target": "self", "moveDirection": 0, "strength": 4.5},
            {"kind": "cripple", "trigger": "everyN", "triggerCount": 2, "duration": 1.8},
            {"kind": "drain", "trigger": "lowTargetHp", "triggerParam": .4, "strength": .35},
            {"kind": "haste", "trigger": "onKill", "duration": 4.0, "strength": .3, "radius": 4.0},
            {"kind": "mark", "trigger": "hit", "duration": 4.0, "damage": 15, "strength": .25},
        ]
        plan["ranged"] = {
            **plan["melee"], "damage": 20, "speed": 26, "radius": .25, "flight": "return",
            "tracking": True, "trackingTarget": "self",
            "effects": [
                {"kind": "bomb", "trigger": "hit", "duration": 2.5, "radius": 2.4, "damage": 35},
                {"kind": "swap", "trigger": "hit", "target": "hit"},
                {"kind": "recall", "trigger": "catch", "duration": 2.0, "strength": .5},
                {"kind": "heal", "trigger": "release", "radius": 4.0, "healAmount": 36},
                {"kind": "power", "trigger": "release", "duration": 5.0, "strength": .25, "radius": 4.0},
                {"kind": "quick", "trigger": "release", "duration": 5.0, "strength": .25, "radius": 4.0},
            ],
        }
        result = FreeRoomTests().validate(plan)
        self.assertEqual(len(result["melee"]["effects"]), 5)
        self.assertEqual(len(result["ranged"]["effects"]), 6)
        self.assertEqual(result["ranged"]["trackingTarget"], "self")

    def test_field_only_ranged_cast_validates(self):
        plan = FreeRoomTests().plan()
        plan["ranged"] = {
            **plan["melee"], "damage": 0, "speed": 10, "radius": .2, "flight": "straight",
            "fieldOnly": True, "fieldAtAim": True,
            "effects": [{"kind": "wave", "trigger": "release", "duration": .8, "radius": 2.2, "damage": 55}],
        }
        result = FreeRoomTests().validate(plan)
        self.assertTrue(result["ranged"]["fieldOnly"])
        self.assertTrue(result["ranged"]["fieldAtAim"])

        plan["ranged"]["damage"] = 10
        with self.assertRaisesRegex(ArtError, "fieldOnly"):
            FreeRoomTests().validate(plan)

    def test_prompts_reflect_updated_wave_and_effects(self):
        brief = combat_design.brief_prompt(combat_form.BALANCE)
        effect = combat_design.effect_prompt()
        self.assertNotIn("非爆炸震波", brief)
        self.assertNotIn("百分比攻击力不受支持", brief)
        self.assertIn("35%", effect)
        self.assertIn("blink", effect)
        self.assertIn("bomb", effect)
        self.assertIn("heal", effect)


if __name__ == "__main__":
    unittest.main()
