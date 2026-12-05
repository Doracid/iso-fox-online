using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.UI;

// Client-only sound presentation. No damage, timing or network protocol changes.
public sealed class GameAudio : MonoBehaviour
{
    private static GameAudio instance;
    internal static bool SettingsOpen => instance != null && instance.panel;
    private readonly Dictionary<string, AudioClip> clips = new();
    private readonly Dictionary<string, float> gates = new();
    private readonly HashSet<Button> buttons = new();
    private readonly AudioSource[] voices = new AudioSource[24];
    private readonly AudioSource[] music = new AudioSource[2];
    private readonly float[] gains = new float[24];
    private readonly bool[] uiVoice = new bool[24];
    private float master, bgm, effects, ui, nextScan, fade = 1;
    private int currentMusic;
    private string theme;
    private bool panel;
    private GameAudioSettings settings;
    private NetworkFox owner;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics() => instance = null;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Boot()
    {
        if (instance != null || SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null) return;
        var bank = Resources.Load<GameAudioBank>("GameAudioBank");
        if (bank == null) { Debug.LogWarning("Missing GameAudioBank; audio is disabled."); return; }
        var go = new GameObject("通用游戏音频");
        instance = go.AddComponent<GameAudio>();
        DontDestroyOnLoad(go);
        foreach (var entry in bank.entries) if (entry.clip != null) instance.clips[entry.id] = entry.clip;
        instance.Initialize();
    }
    private AudioSource Source(string label, bool loop)
    {
        var go = new GameObject(label); go.transform.SetParent(transform);
        var source = go.AddComponent<AudioSource>(); source.playOnAwake = false; source.loop = loop;
        source.spatialBlend = 0; source.dopplerLevel = 0; source.ignoreListenerPause = true;
        return source;
    }
    private void Initialize()
    {
        master = PlayerPrefs.GetFloat("audio.master", .8f); bgm = PlayerPrefs.GetFloat("audio.music", .24f);
        effects = PlayerPrefs.GetFloat("audio.effects", .7f); ui = PlayerPrefs.GetFloat("audio.ui", .55f);
        for (int i = 0; i < voices.Length; i++) voices[i] = Source("音效 " + i, false);
        for (int i = 0; i < music.Length; i++) music[i] = Source("音乐 " + i, true);
        ChangeTheme("Music/Lobby_Loop");
    }
    private void ChangeTheme(string id)
    {
        if (theme == id || !clips.TryGetValue(id, out var clip)) return;
        theme = id; currentMusic = 1 - currentMusic; fade = 0;
        var source = music[currentMusic]; source.Stop(); source.clip = clip; source.volume = 0; source.Play();
    }
    private void Update()
    {
        if (voices[0] == null) return;
        owner = NetworkManager.Singleton?.LocalClient?.PlayerObject?.GetComponent<NetworkFox>();
        var arena = MatchArena.Active;
        bool fighting = owner != null && owner.InMatchArena && arena != null && (arena.Round.Phase == ArenaPhase.Playing
            || (arena.Round.Phase == ArenaPhase.Results && arena.FinishAge < ArenaFinishPresentation.RevealAt));
        ChangeTheme(fighting ? (arena.Round.Wave >= 4 ? "Music/Tension_Loop" : "Music/Battle_Loop") : "Music/Lobby_Loop");
        fade = Mathf.MoveTowards(fade, 1, Time.unscaledDeltaTime / 1.2f);
        float focus = Application.isFocused ? 1 : .18f;
        for (int i = 0; i < music.Length; i++)
        { music[i].volume = master * bgm * focus * (i == currentMusic ? fade : 1 - fade); if (i != currentMusic && fade >= 1 && music[i].isPlaying) music[i].Stop(); }
        for (int i = 0; i < voices.Length; i++) if (voices[i].isPlaying) voices[i].volume = gains[i] * master * (uiVoice[i] ? ui : effects) * focus;
        if (Time.unscaledTime >= nextScan)
        {
            nextScan = Time.unscaledTime + 1;
            buttons.RemoveWhere(b => b == null);
            foreach (var b in FindObjectsByType<Button>(FindObjectsInactive.Include))
                if (buttons.Add(b)) b.onClick.AddListener(Click);
            if (gates.Count > 512) gates.Clear();
        }
        if (owner?.NicknameInputActive != true && owner?.ShopOpen != true &&
            (Input.GetKeyDown(KeyCode.F8) || (panel && Input.GetKeyDown(KeyCode.Escape) && !settings.CloseAiPicker())))
            ToggleSettings();
    }
    internal static void Round(ArenaRound before, ArenaRound next)
    {
        if (before.Phase == next.Phase) return;
        if (next.Phase == ArenaPhase.Countdown) Play("UI/UI_Confirm", Vector2.zero, true);
    }
    internal static void Result(ArenaRound round, byte team)
    {
        Play(round.Winner != 0 && round.Winner == team ? "UI/Match_Victory" : "UI/Match_Defeat", Vector2.zero, true);
    }
    private static void Click() => Play("UI/UI_Click", Vector2.zero, true);
    internal static void Attack(bool ranged, float damage, Vector2 point, ulong emitter)
    {
        string id = ranged ? "Attack/Ranged_Fire_" : damage >= 30 ? "Attack/Melee_Heavy_" : "Attack/Melee_Swing_";
        Play(id + Random.Range(1, 4).ToString("00"), point, false, emitter, .075f, id);
    }
    internal static void Hit(float damage, bool projectile, Vector2 point)
    {
        if (damage <= 0) return;
        Play(projectile ? "Impact/Projectile_Hit" : (damage >= 30 ? "Impact/Hit_Heavy_" : "Impact/Hit_Light_") + Random.Range(1, 4).ToString("00"), point, false, 0, .045f, "impact");
    }
    internal static void Visual(FormVfxEvent evt, double now, bool local = false)
    {
        if (evt.Channel != 0 || now - evt.Started > .3 || evt.Duration <= 0) return;
        string id = evt.Kind switch {
            FormVisual.shield => "Player/Shield_Gain", FormVisual.root => "Skills/Root_Apply",
            FormVisual.cleanse => "Skills/Cleanse",
            FormVisual.heal when evt.Radius > 0 => "Player/Heal_Pickup",
            FormVisual.wave => "Skills/Wave_Expand",
            FormVisual.blast => evt.Facing == 1 ? "Skills/Bomb_Explode" : "Skills/Explosion",
            FormVisual.blink => "Skills/Blink", FormVisual.swap => "Skills/Swap",
            FormVisual.cripple => "Skills/Cripple_Apply",
            FormVisual.bomb => "Skills/Bomb_Attach",
            FormVisual.drain => "Skills/Drain_Leech",
            FormVisual.recall => evt.Radius > 0 ? "Skills/Recall_Mark" : "Skills/Recall_Return",
            FormVisual.bloodpact => "Skills/Pact_Blood",
            FormVisual.whiffbacklash => "Skills/Pact_Backlash",
            FormVisual.vulnerable => "Skills/Pact_Vulnerable",
            FormVisual.friendlyfire => "Skills/Pact_FriendlyFire",
            FormVisual.haste => "Player/MoveSpeed_Pickup", FormVisual.power => "Player/Damage_Pickup",
            FormVisual.quick => "Player/AttackSpeed_Pickup",
            FormVisual.trap => "Skills/Trap_Set",
            FormVisual.pull => evt.Radius > 0 ? "Skills/Pull_Wind" : "Skills/Pull_Tug",
            FormVisual.mark or FormVisual.poison or FormVisual.burn or FormVisual.slow => "Skills/Status_Apply",
            FormVisual.charge or FormVisual.dash or FormVisual.parry or FormVisual.delayed => "Skills/Area_Spawn",
            FormVisual.ground or FormVisual.pulse or FormVisual.moving => "Skills/Area_Spawn",
            _ => null };
        if (id != null) Play(id, evt.Point, local, evt.Owner, .14f);
    }
    internal static void Play(string id, Vector2 point, bool local = false, ulong emitter = 0, float interval = .08f, string group = null)
    {
        var audio = instance; if (audio == null || audio.voices[0] == null) return;
        if (!audio.clips.TryGetValue("SFX/" + id, out var clip)) return;
        string key = (group ?? id) + ":" + emitter;
        if (audio.gates.TryGetValue(key, out var until) && Time.unscaledTime < until) return;
        float gain = 1, pan = 0;
        if (!local)
        {
            Vector2 listener = audio.owner != null ? (Vector2)audio.owner.transform.position : (Camera.main != null ? (Vector2)Camera.main.transform.position : Vector2.zero);
            gain = 1 - Mathf.InverseLerp(3, 24, Vector2.Distance(listener, point));
            if (gain <= .01f) return;
            if (Camera.main != null) pan = Mathf.Clamp((Camera.main.WorldToViewportPoint(point).x - .5f) * 1.2f, -.7f, .7f);
        }
        int selected = -1, same = 0;
        for (int i = 0; i < audio.voices.Length; i++)
        { if (!audio.voices[i].isPlaying && selected < 0) selected = i; if (audio.voices[i].isPlaying && audio.voices[i].clip == clip) same++; }
        if (same >= 3) return;
        if (selected < 0 && local)
            for (int i = 0; i < audio.voices.Length; i++) if (!audio.uiVoice[i]) { selected = i; break; }
        if (selected < 0) return;
        audio.gates[key] = Time.unscaledTime + interval;
        var source = audio.voices[selected]; source.Stop(); source.clip = clip; source.panStereo = pan;
        audio.gains[selected] = gain; audio.uiVoice[selected] = id.StartsWith("UI/");
        source.volume = gain * audio.master * (audio.uiVoice[selected] ? audio.ui : audio.effects) * (Application.isFocused ? 1 : .18f); source.Play();
    }
    public static void ToggleSettings()
    {
        if (instance == null) return;
        if (instance.settings == null)
        {
            var go = new GameObject("声音设置", typeof(RectTransform)); go.transform.SetParent(instance.transform, false);
            instance.settings = go.AddComponent<GameAudioSettings>(); instance.settings.Initialize(instance);
        }
        instance.panel = !instance.panel; instance.settings.SetVisible(instance.panel);
    }
    internal float Volume(int channel) => channel switch { 0 => master, 1 => bgm, 2 => effects, _ => ui };
    internal void SetVolume(int channel, float value)
    {
        value = Mathf.Clamp01(value);
        switch (channel) { case 0: master = value; break; case 1: bgm = value; break; case 2: effects = value; break; default: ui = value; break; }
        SaveVolumes();
    }
    private void SaveVolumes()
    { PlayerPrefs.SetFloat("audio.master", master); PlayerPrefs.SetFloat("audio.music", bgm); PlayerPrefs.SetFloat("audio.effects", effects); PlayerPrefs.SetFloat("audio.ui", ui); PlayerPrefs.Save(); }
    private void OnDestroy()
    { foreach (var b in buttons) if (b != null) b.onClick.RemoveListener(Click); if (instance == this) instance = null; }
}
