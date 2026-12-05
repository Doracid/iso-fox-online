"""Run the shared Unity combat rules against reproducible targets before drawing skills."""
import functools
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import tempfile

from drawn_animation import ArtError


ROOT = Path(__file__).resolve().parent.parent
PROJECT = ROOT / "AIService" / "combat_sim" / "CombatSimulation.csproj"
BALANCE = ROOT / "Assets" / "Resources" / "FormCombatBalance.json"
REVIEW_STEP = "实战输出验收"
TUNE_STEP = "本地调整技能数值"

SLOTS = {"melee": "左键", "ranged": "右键", "mixed": "双键交替", "ally": "队友护盾"}
MOTIONS = {"stationary": "静止", "strafe": "横移", "retreat": "后退"}
UTILITY = {"slow", "ground", "root", "pull", "shield", "cleanse", "mark", "cripple", "blink", "swap", "recall", "heal", "haste", "power", "quick", "drain"}
DAMAGE_EFFECTS = {"poison", "burn", "pulse", "wave", "trap", "moving", "blast", "bomb"}


def editor_data():
    override = os.environ.get("COMBAT_UNITY_DATA")
    if override:
        return Path(override)
    try:
        instance = json.loads((ROOT / "Library" / "EditorInstance.json").read_text(encoding="utf-8-sig"))
        location = Path(instance["app_contents_path"])
        if location.is_dir():
            return location
    except (OSError, ValueError, KeyError):
        pass

    version = re.search(r"(?m)^m_EditorVersion: (\S+)",
                        (ROOT / "ProjectSettings" / "ProjectVersion.txt").read_text("utf-8")).group(1)
    if os.name == "nt":
        base = Path(os.environ.get("ProgramFiles", "C:/Program Files")) / "Unity" / "Hub" / "Editor"
        hub = Path(os.environ.get("APPDATA", str(Path.home() / "AppData" / "Roaming"))) / "UnityHub"
        relative = Path(version) / "Editor" / "Data"
    else:
        base = Path("/Applications/Unity/Hub/Editor")
        hub = Path.home() / "Library" / "Application Support" / "UnityHub"
        relative = Path(version) / "Unity.app" / "Contents"

    try:
        custom = json.loads((hub / "secondaryInstallPath.json").read_text(encoding="utf-8-sig"))
        if isinstance(custom, str) and custom:
            location = Path(custom) / relative
            if location.is_dir():
                return location
    except (OSError, ValueError):
        pass
    return base / relative


def run_local(command, *, timeout, env, request=None):
    return subprocess.run(command, cwd=ROOT, env=env, input=request, capture_output=True,
                          encoding="utf-8", errors="replace", timeout=timeout, check=False,
                          creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))


@functools.lru_cache(maxsize=1)
def runner():
    data = editor_data()
    if not (data / "Managed" / "UnityEngine" / "UnityEngine.CoreModule.dll").is_file():
        raise ArtError("找不到实战验收使用的 Unity 模块。请打开 3.1 工程，或设置 COMBAT_UNITY_DATA 指向 Unity Editor/Data。")
    name = "dotnet.exe" if os.name == "nt" else "dotnet"
    embedded = data / "DotNetSdk" / name
    dotnet = str(embedded) if embedded.is_file() else shutil.which(name)
    if not dotnet:
        raise ArtError("实战验收需要 Unity 内置的 .NET SDK 或本机 .NET 8 SDK。")

    work = tempfile.TemporaryDirectory(prefix="combat-simulation-")
    root = Path(work.name)
    env = {**os.environ, "DOTNET_CLI_HOME": str(root / "cli"), "DOTNET_NOLOGO": "1",
           "DOTNET_CLI_TELEMETRY_OPTOUT": "1", "DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE": "1"}
    if os.name == "nt":
        # The offline project has no package sources; keep NuGet user settings isolated too.
        (root / "config").mkdir()
        env["APPDATA"] = str(root / "config")
    args = [dotnet, "build", str(PROJECT), "--configuration", "Release", "--output", str(root / "bin"),
            "--nologo", "--verbosity", "quiet", f"-p:UnityData={data}",
            f"-p:BaseIntermediateOutputPath={root / 'obj'}/",
            f"-p:MSBuildProjectExtensionsPath={root / 'obj'}/", "-p:UseSharedCompilation=false"]
    args.append(f"-p:RestoreConfigFile={PROJECT.parent / 'NuGet.Config'}")
    try:
        result = run_local(args, env=env, timeout=90)
        if result.returncode != 0:
            print("Combat simulation build failed:", (result.stdout + result.stderr)[-2500:], flush=True)
            raise ArtError("实战验收程序编译失败，请查看本机生成服务日志。")
    except (OSError, subprocess.TimeoutExpired) as error:
        work.cleanup()
        raise ArtError("实战验收程序启动失败或超时。") from error
    except ArtError:
        work.cleanup()
        raise
    return dotnet, root / "bin" / "CombatSimulation.dll", env, work


def simulate(profile):
    dotnet, dll, env, _ = runner()
    try:
        result = run_local([dotnet, str(dll), str(BALANCE)], env=env, timeout=15,
                           request=json.dumps(profile, ensure_ascii=False, allow_nan=False))
    except (OSError, subprocess.TimeoutExpired) as error:
        raise ArtError("实战验收程序启动失败或超时。") from error
    if result.returncode != 0:
        print("Combat simulation failed:", result.stderr[-1800:], flush=True)
        raise ArtError("实战验收程序执行失败，请查看本机生成服务日志。")
    try:
        return json.loads(result.stdout)
    except ValueError as error:
        raise ArtError("实战验收程序未返回有效测试报告。") from error


def scenario_name(row):
    return f"{SLOTS[row['slot']]} · {row['distance']:.2f} 格 · {MOTIONS[row['motion']]}"


def review(profile, theoretical, balance, run=simulate):
    measured = run(profile)
    fox = measured["foxDps"]
    mode = next(entry for entry in balance["styles"] if entry["id"] == profile["style"])
    # Start conservatively from the existing style's lower band and the measured fox reference.
    dps_floor = min(mode["dps"][0] * .55, fox * .35)
    rows = measured["scenarios"]
    for row in rows:
        single = theoretical.get(row["slot"])
        if single:
            row["theoreticalDps"] = single["单槽理论 DPS"]
            if row["theoreticalDps"] > 0:
                row["dpsRatio"] = round(row["dps"] / row["theoreticalDps"], 3)
    main = {}
    failed = []
    failed_slots = []
    for slot in ("melee", "ranged"):
        skill = profile[slot]
        if not skill["enabled"]:
            continue
        previous_failures = len(failed)
        distance = measured["near" if slot == "melee" else "medium"]
        relevant = {row["motion"]: row for row in rows if row["slot"] == slot
                    and abs(row["distance"] - distance) < .001}
        stationary, strafe, retreat = (relevant[key] for key in MOTIONS)
        main[slot] = relevant
        claimed = theoretical[slot]["单槽理论 DPS"]
        kinds = {effect["kind"] for effect in skill["effects"]}
        control = max(row["controlSeconds"] for row in relevant.values())
        defense = max(row["preventedDamage"] for row in relevant.values())
        ally_tests = [row for row in rows if row["slot"] == "ally"] if slot == "ranged" else []
        if ally_tests:
            defense = max(defense, max(row["preventedDamage"] for row in ally_tests))
            if max(row["contactRate"] for row in ally_tests) == 0:
                failed.append("右键的护盾投射物没有在测试中命中队友。")
        utility_realized = bool(kinds & UTILITY) and (control >= .15 or defense >= 2)
        if skill["damage"] == 0 and "mark" in kinds and profile["ranged" if slot == "melee" else "melee"]["enabled"]:
            close_mix = [row["dps"] for row in rows if row["slot"] == "mixed" and row["motion"] == "stationary"]
            other = "ranged" if slot == "melee" else "melee"
            close_other = [row["dps"] for row in rows if row["slot"] == other and row["motion"] == "stationary"
                           and abs(row["distance"] - measured["near"]) < .001]
            utility_realized |= bool(close_mix and close_other and close_mix[0] - close_other[0] >= 1)
        if skill.get("action") == "parry":
            utility_realized |= defense >= 2
        if claimed <= .01 or skill["damage"] == 0 and not kinds & DAMAGE_EFFECTS:
            if not utility_realized:
                failed.append(f"{SLOTS[slot]}没有在主场景造成伤害，也未产生可测的控制、防护或反击收益。")
            if len(failed) != previous_failures:
                failed_slots.append(slot)
            continue

        stationary_floor = max(min(dps_floor, claimed * .8), claimed * .45)
        if stationary["dps"] < stationary_floor:
            first = stationary["firstDamageSeconds"]
            first_text = "无伤害" if first is None else f"{first:.2f} 秒"
            reason = (f"{scenario_name(stationary)}的实测 DPS 为 {stationary['dps']:.2f}，"
                      f"低于验收线 {stationary_floor:.2f}。首伤 {first_text}，"
                      f"平均跳伤 {stationary['ticksPerCast']:.1f} 次。")
            if slot == "melee" and skill.get("action") == "dash" and stationary["contactRate"] == 0:
                reason += "近战在突进结束后才判定，当前判定打不到近处目标。修正命中范围，并让动作和特效与实际范围一致。"
            failed.append(reason)
        if slot == "ranged" and not utility_realized:
            mobile = strafe["dps"] * .6 + retreat["dps"] * .4
            mobile_floor = min(claimed * .35, dps_floor * .7)
            if mobile < mobile_floor:
                failed.append(f"右键在 {distance:.2f} 格的横移/后退实测 DPS 为 "
                              f"{strafe['dps']:.1f}/{retreat['dps']:.1f}，加权后 {mobile:.1f} 低于 {mobile_floor:.1f}。"
                              f"造成伤害的出手比例为 {strafe['damageRate']:.0%}/{retreat['damageRate']:.0%}，"
                              f"平均跳伤 {strafe['ticksPerCast']:.1f}/{retreat['ticksPerCast']:.1f}。")

        if len(failed) != previous_failures:
            failed_slots.append(slot)
    return {"通过": not failed, "失败原因": failed, "失败槽位": failed_slots, "小狐狸静止近身实测 DPS": fox,
            "本风格的起始 DPS 参考线": round(dps_floor, 2), "主场景": main,
            "场景明细": rows}
