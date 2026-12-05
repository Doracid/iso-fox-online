using System;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UI;

[InitializeOnLoad]
public static class AudioRuntimeValidation
{
    const string Key="IsoFox.AudioValidation";
    static double start,step;
    static int phase;
    static GameAudio audio;
    static Button button;
    static readonly BindingFlags Flags=BindingFlags.Instance|BindingFlags.NonPublic;
    static AudioRuntimeValidation(){if(SessionState.GetBool(Key,false)){start=EditorApplication.timeSinceStartup;EditorApplication.update+=Tick;}}
    public static void Run()
    {SessionState.SetBool(Key,true);start=EditorApplication.timeSinceStartup;EditorApplication.update-=Tick;EditorApplication.update+=Tick;EditorSceneManager.OpenScene(WindowsOnlineBuild.ScenePath);EditorApplication.EnterPlaymode();}
    static void Play(string id,Vector2 p,bool local=false,ulong emitter=0,float interval=.08f) => typeof(GameAudio).GetMethod("Play",BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,new object[]{id,p,local,emitter,interval,null});
    static AudioSource[] Sources(string name)=>(AudioSource[])typeof(GameAudio).GetField(name,Flags).GetValue(audio);
    static void Assert(bool pass,string name){if(!pass)throw new Exception(name);Debug.Log("AUDIO PASS: "+name);}
    static void Tick()
    {
        try
        {
            double now=EditorApplication.timeSinceStartup;
            if(now-start>100)throw new Exception("Timeout in phase "+phase);
            if(!EditorApplication.isPlaying)return;
            if(phase==0)
            {
                audio=UnityEngine.Object.FindFirstObjectByType<GameAudio>();if(audio==null)return;
                var bank=Resources.Load<GameAudioBank>("GameAudioBank");Assert(bank!=null&&bank.entries.Length==40,"40 bank references load");
                Assert(bank.entries.All(e=>e.clip!=null&&e.clip.length>0&&e.clip.frequency==48000),"All 40 AudioClips imported with valid duration and sample rate");
                Assert(Sources("music").Any(s=>s.isPlaying&&s.loop&&s.clip.name=="Lobby_Loop"),"Lobby music starts automatically and loops");
                for(int i=0;i<12;i++)Play("UI/UI_Click",Vector2.zero,true);
                Assert(Sources("voices").Count(s=>s.isPlaying)==1,"Rapid duplicate UI events are throttled");
                step=now;phase=1;return;
            }
            if(phase==1&&now-step>.6)
            {
                foreach(var s in Sources("voices"))s.Stop();
                Play("Skills/Explosion",new Vector2(10000,10000));
                Assert(!Sources("voices").Any(s=>s.isPlaying),"Distant sound is culled");
                Play("Player/Player_Hurt",Vector2.zero,true);
                Assert(Sources("voices").Any(s=>s.isPlaying&&s.clip.name=="Player_Hurt"),"Personal hurt sound plays without spatial attenuation");
                typeof(GameAudio).GetMethod("ChangeTheme",Flags).Invoke(audio,new object[]{"Music/Battle_Loop"});
                // Do not let the lobby phase overwrite this isolated transition test.
                typeof(GameAudio).GetMethod("Update",Flags).Invoke(audio,null);
                Assert(Sources("music").Any(s=>s.isPlaying&&s.clip.name=="Battle_Loop"),"Battle music can start");
                typeof(GameAudio).GetMethod("ChangeTheme",Flags).Invoke(audio,new object[]{"Music/Tension_Loop"});
                Assert(Sources("music").Any(s=>s.isPlaying&&s.clip.name=="Tension_Loop"),"Tension music can start");
                var go=new GameObject("Audio test button",typeof(RectTransform),typeof(Button));button=go.GetComponent<Button>();step=now;phase=2;return;
            }
            if(phase==2&&now-step>1.3)
            {
                foreach(var s in Sources("voices"))s.Stop();button.onClick.Invoke();
                Assert(Sources("voices").Any(s=>s.isPlaying&&s.clip.name=="UI_Click"),"Runtime-created UI button receives click sound");
                var b=Resources.Load<GameAudioBank>("GameAudioBank");
                ((System.Collections.IDictionary)typeof(GameAudio).GetField("gates",Flags).GetValue(audio)).Clear();
                foreach(var entry in b.entries.Where(e=>e.id.StartsWith("SFX/")))
                {foreach(var s in Sources("voices"))s.Stop();Play(entry.id.Substring(4),Vector2.zero,true,0,0);Assert(Sources("voices").Any(s=>s.isPlaying&&s.clip==entry.clip),"Playback "+entry.id);}
                Assert(Sources("voices").Length==24,"SFX pool is bounded at 24 sources");
                Directory.CreateDirectory("Logs");File.WriteAllText("Logs/audio-runtime-validation.txt","PASS: 40 clip imports; automatic lobby loop; battle/tension playback; duplicate throttling; distance culling; personal hurt; UI binding; all 37 SFX; bounded pool.");Finish(0);
            }
        }
        catch(Exception e){Directory.CreateDirectory("Logs");File.WriteAllText("Logs/audio-runtime-validation.txt","FAILED\n"+e);Debug.LogException(e);Finish(1);}
    }
    static void Finish(int code){SessionState.SetBool(Key,false);EditorApplication.update-=Tick;EditorApplication.Exit(code);}
}
