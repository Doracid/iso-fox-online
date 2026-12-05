"""Original synthesized game audio. No samples, downloaded music, or external model calls."""
from pathlib import Path
import argparse, json, math, uuid, wave, hashlib
import numpy as np

SR = 48000
rng = np.random.default_rng(32023)
parser = argparse.ArgumentParser()
parser.add_argument('--output', required=True, type=Path)
args = parser.parse_args()
OUT = args.output
records = []

def time(d): return np.arange(round(d*SR))/SR
def hz(m): return 440*2**((m-69)/12)
def env(n, attack=.004, release=.04):
    e=np.ones(n);a=min(n//2,max(1,int(attack*SR)));r=min(n-a,max(1,int(release*SR)))
    e[:a]=np.sin(np.linspace(0,np.pi/2,a))**2;e[-r:]=np.cos(np.linspace(0,np.pi/2,r))**2
    return e
def noise(d, low=100, high=6000):
    x=rng.normal(0,1,len(time(d)))
    f=np.fft.rfftfreq(len(x),1/SR)
    response=1/np.sqrt((1+(low/np.maximum(f,1))**4)*(1+(f/high)**4))
    return np.fft.irfft(np.fft.rfft(x)*response,n=len(x))
def sweep(d, f0, f1):
    t=time(d);f=f0*(f1/f0)**(t/d)
    return np.sin(2*np.pi*np.cumsum(f)/SR)*env(len(t),.002,min(.08,d*.3))
def mallet(m,d,bright=1):
    t=time(d);f=hz(m);x=np.zeros(len(t))
    for ratio,gain,decay in [(1,1,2.8),(2,.24*bright,5),(3,.10*bright,8),(4.01,.04*bright,12)]:
        x+=gain*np.sin(2*np.pi*f*ratio*t)*np.exp(-t*decay/max(.3,d))
    return x*env(len(t),.005,.07)
def pad(m,d):
    t=time(d);f=hz(m)
    return (np.sin(2*np.pi*f*t)+.24*np.sin(2*np.pi*f*1.003*t)+.12*np.sin(4*np.pi*f*t))*env(len(t),.12,.3)*.55
def bass(m,d):
    t=time(d);f=hz(m)
    return (np.sin(2*np.pi*f*t)+.18*np.sin(4*np.pi*f*t))*env(len(t),.008,.055)*np.exp(-t*1.2)
def kick():
    t=time(.23);f=48+115*np.exp(-t*38)
    return np.sin(2*np.pi*np.cumsum(f)/SR)*np.exp(-t*21)*env(len(t),.001,.03)
def snare():
    t=time(.16)
    return (noise(.16,500,7500)*.45+np.sin(2*np.pi*185*t)*.25)*np.exp(-t*30)*env(len(t),.001,.025)
def hat():
    t=time(.055);return noise(.055,5500,14000)*np.exp(-t*90)*env(len(t),.001,.01)*.5
def mix(*parts):
    n=max(len(p) for p in parts);x=np.zeros(n)
    for p in parts:x[:len(p)]+=p
    return x
def delay(x,seconds,gain):
    return mix(x,np.pad(x*gain,(round(seconds*SR),0)))
def notes(seq, spacing=.085, dur=.18):
    return mix(*(np.pad(mallet(m,dur)*.55,(round(i*spacing*SR),0)) for i,m in enumerate(seq)))
def meta(path, music=False):
    mp=Path(str(path)+'.meta')
    if mp.exists():return
    mp.write_text('fileFormatVersion: 2\nguid: '+uuid.uuid4().hex+'''
AudioImporter:
  externalObjects: {}
  serializedVersion: 7
  defaultSettings:
    serializedVersion: 2
    loadType: '''+('2' if music else '0')+'''
    sampleRateSetting: 0
    sampleRateOverride: 48000
    compressionFormat: '''+('1' if music else '0')+'''
    quality: 0.7
    conversionMode: 0
  platformSettingOverrides: {}
  forceToMono: '''+('0' if music else '1')+'''
  normalize: 0
  preloadAudioData: '''+('0' if music else '1')+'''
  loadInBackground: 1
  ambisonic: 0
  3D: 1
  userData:
  assetBundleName:
  assetBundleVariant:
''',encoding='utf-8')
def save(name,x,label,peak=.65,music=False,**extra):
    x=np.asarray(x,dtype=np.float64);x-=np.mean(x,axis=0)
    if not music:x*=env(len(x),.002,.025)[:,None] if x.ndim==2 else env(len(x),.002,.025)
    x=np.tanh(x);x*=peak/max(1e-8,float(np.max(np.abs(x))))
    if music:
        # Only correct the last 2 ms; preserve the musical loop length and wraparound tails.
        n=96;x[-n:]+=(x[0]-x[-1])*np.linspace(0,1,n)[:,None]
    x=np.clip(x,-.98,.98);pcm=np.round(x*32767).astype('<i2')
    path=OUT/name;path.parent.mkdir(parents=True,exist_ok=True)
    with wave.open(str(path),'wb') as f:
        f.setnchannels(1 if x.ndim==1 else x.shape[1]);f.setsampwidth(2);f.setframerate(SR);f.writeframes(pcm.tobytes())
    meta(path,music)
    records.append(dict(file=name,label=label,duration=round(len(x)/SR,4),channels=1 if x.ndim==1 else x.shape[1],peakDb=round(20*np.log10(max(1e-8,np.max(np.abs(x)))),2),rmsDb=round(20*np.log10(max(1e-8,np.sqrt(np.mean(x*x)))),2),sha256=hashlib.sha256(path.read_bytes()).hexdigest(),**extra))
    print(name,flush=True)

def effects():
    for i in range(3):
        v=1+(i-1)*.055
        t=time(.18);save(f'SFX/Attack/Melee_Swing_{i+1:02}.wav',mix(noise(.18,350,6500)*np.sin(np.pi*t/.18)**2*.7,sweep(.14,760*v,260*v)*.1),'通用挥击',.42)
        t=time(.30);save(f'SFX/Attack/Melee_Heavy_{i+1:02}.wav',mix(noise(.30,100,4200)*np.sin(np.pi*t/.30)**2*.8,sweep(.27,300*v,70*v)*.32),'通用重挥击',.53)
        t=time(.16);save(f'SFX/Impact/Hit_Light_{i+1:02}.wav',(noise(.16,250,7000)*.55+np.sin(2*np.pi*210*v*t)*.45)*np.exp(-t*34),'通用轻命中',.58)
        t=time(.28);save(f'SFX/Impact/Hit_Heavy_{i+1:02}.wav',(noise(.28,100,5000)*.7+np.sin(2*np.pi*100*v*t)*.7)*np.exp(-t*20),'通用重命中',.72)
        save(f'SFX/Attack/Ranged_Fire_{i+1:02}.wav',mix(sweep(.12,1100*v,260*v)*.45,noise(.09,1200,8500)*env(len(time(.09)))*.2),'通用远程发射',.40)
    save('SFX/Impact/Projectile_Hit.wav',mix(sweep(.12,620,125)*.5,noise(.15,550,7000)*np.exp(-time(.15)*35)),'弹丸命中',.56)
    save('SFX/Player/Player_Hurt.wav',mix(sweep(.24,350,135)*.55,noise(.15,350,3200)*np.exp(-time(.15)*25)*.3),'自身受伤',.62)
    save('SFX/Player/Dash.wav',noise(.27,400,7000)*np.sin(np.pi*time(.27)/.27)**1.5,'冲刺掠过',.46)
    save('SFX/Player/Heal_Pickup.wav',delay(notes([76,79,83,88],.085,.25),.08,.2),'拾取血包并回血',.48)
    save('SFX/Player/Shield_Gain.wav',mix(notes([67,74,79],.04,.36)*.6,sweep(.3,170,450)*.18),'获得护盾',.48)
    save('SFX/Player/Shield_Break.wav',mix(notes([91,85,78],.025,.16)*.3,noise(.3,2500,11000)*np.exp(-time(.3)*19)*.6,sweep(.17,390,90)*.3),'护盾破碎',.62)
    save('SFX/Player/Death.wav',delay(notes([67,62,55,43],.10,.3),.1,.18),'角色阵亡',.56)
    save('SFX/Skills/Root_Apply.wav',mix(sweep(.20,800,200)*.45,noise(.15,650,4000)*np.exp(-time(.15)*38)*.4),'定身施加',.48)
    save('SFX/Skills/Area_Spawn.wav',mix(sweep(.32,100,240)*.4,noise(.28,200,2200)*np.sin(np.pi*time(.28)/.28)*.25),'区域落地',.45)
    save('SFX/Skills/Wave_Expand.wav',mix(sweep(.45,190,48)*.65,noise(.5,120,3800)*np.sin(np.pi*time(.5)/.5)**2*.6),'冲击波扩散',.64)
    t=time(.75);save('SFX/Skills/Explosion.wav',mix(kick()*.9,noise(.75,60,5800)*np.exp(-t*8)*.9,sweep(.55,95,32)*.5),'爆炸',.78)
    t=time(.25);save('SFX/Skills/DamageOverTime_Tick.wav',noise(.25,500,3500)*np.exp(-t*24)*.3+sweep(.25,300,180)*.15,'持续伤害轻提示',.20)
    save('SFX/UI/UI_Click.wav',mallet(79,.08)*.6,'界面点击',.28)
    save('SFX/UI/UI_Confirm.wav',notes([72,79],.07,.17),'界面确认',.38)
    save('SFX/UI/UI_Error.wav',notes([56,55],.095,.14),'操作失败',.34)
    save('SFX/UI/Ready_Left.wav',notes([79,84],.05,.16),'左键技能就绪',.30)
    save('SFX/UI/Ready_Right.wav',notes([76,83],.07,.18),'右键技能就绪',.30)
    save('SFX/UI/Match_Victory.wav',delay(notes([60,64,67,72,76,79],.11,.55),.14,.22),'胜利结算',.56)
    save('SFX/UI/Match_Defeat.wav',delay(notes([67,63,60,55],.16,.6),.15,.18),'失败结算',.47)

def arena_pickups():
    # A rising glide with a light rush of air.
    wind_time = time(.27)
    wind = noise(.27, 900, 6700) * np.sin(np.pi * wind_time / .27)**2
    glide = sweep(.28, 320, 1320) * env(len(time(.28)), .035, .09)
    sparkle = np.pad(mallet(88, .15, .65), (round(.18 * SR), 0))
    save('SFX/Player/MoveSpeed_Pickup.wav', mix(.28 * wind, .52 * glide, .24 * sparkle),
         '拾取移速增益', .46)

    # A single heavier strike with an octave and fifth in the ringing tail.
    strike_time = time(.39)
    ring = sum(gain * np.sin(2 * np.pi * hz(note) * strike_time) * np.exp(-decay * strike_time)
               for note, gain, decay in [(52, .78, 10), (64, .28, 7), (71, .22, 9), (88, .14, 15)])
    strike = mix(ring * env(len(strike_time), .005, .085),
                 .31 * sweep(.16, 195, 88), .24 * noise(.07, 450, 5800) * np.exp(-time(.07) * 56))
    save('SFX/Player/Damage_Pickup.wav', strike, '拾取伤害增益', .52)

    # Two bright, tightly spaced notes with a soft echo.
    first = mallet(82, .12, 1.25) * .65
    second = np.pad(mallet(91, .19, 1.2), (round(.082 * SR), 0))
    save('SFX/Player/AttackSpeed_Pickup.wav', delay(mix(first, second), .05, .14),
         '拾取攻速增益', .47)

def music(name,bpm,bars,mode):
    beat=60/bpm;length=round(bars*4*beat*SR);x=np.zeros((length,2),dtype=np.float32)
    def put(y,at,gain=1,pan=0):
        start=round(at*SR);idx=(start+np.arange(len(y)))%length
        x[idx,0]+=y*(gain*np.sqrt((1-pan)*.5));x[idx,1]+=y*(gain*np.sqrt((1+pan)*.5))
    # Original motif over Cmaj9 / Am7 / Fmaj9 / G6 with alternate voicings.
    chords=[[48,55,59,64],[45,52,55,60],[41,48,55,60],[43,50,57,62]]
    melody=[[76,79,74,72,71,74],[72,76,79,76,74,72],[69,72,76,79,76,72],[74,71,67,69,71,74]]
    for bar in range(bars):
        block=bar//8;ch=chords[(bar//2)%4];root=ch[0]-12;at=bar*4*beat
        intensity=.65 if mode=='lobby' else (1 if mode=='tension' else (.65 if block in (0,3) else .9))
        # Soft stereo harmonic bed, decaying plucks and syncopated bass.
        for k,m in enumerate(ch):put(pad(m+12,4.5*beat),at,.043 if mode=='lobby' else .028,(k-1.5)*.38)
        pattern=[0,2,1,3,2,1,3,2]
        for k,c in enumerate(pattern):
            if mode=='lobby' and block%4==0 and k%2:continue
            put(mallet(ch[c]+24,.32 if mode!='lobby' else .5,.5),at+k*.5*beat,.047 if mode=='lobby' else .036,(-.55 if k%2 else .55))
        for pos,m in [(0,root),(1.5,root),(2.5,root+7),(3.5,root+12)]:
            put(bass(m,.40*beat),at+pos*beat,.115 if mode=='lobby' else .16)
        if bar%2==0 and (mode=='lobby' or block%3!=0):
            seq=melody[(bar//2)%4];rhythm=[0,.75,1.5,2.5,4,5.5]
            for k,(m,pos) in enumerate(zip(seq,rhythm)):
                # Last phrase resolves to tonic; tension uses sparse, higher pulses instead of a busy lead.
                if mode=='tension' and k%2:continue
                if bar>=bars-2 and k>=4:m=72 if k==5 else 74
                put(mallet(m,.65*beat,.55),at+pos*beat,.065 if mode=='lobby' else .045,.10*np.sin(k))
        for pos in ([0,2.5] if mode=='lobby' else [0,1.5,2,3.5]):put(kick(),at+pos*beat,.16*intensity)
        for pos in [1,3]:put(snare(),at+pos*beat,.075*intensity,.10)
        for k in range(8):put(hat(),at+k*.5*beat,.035*intensity if k%2 else .025*intensity,(-.35 if k%2 else .35))
        if mode=='tension' or (mode=='battle' and block in (2,5)):
            for k in range(4):put(mallet(ch[k]+12,.17,.3),at+(k+.25)*beat,.055,0)
        if bar%8==7 and mode!='lobby':
            for k in range(4):put(snare(),at+(3+k*.25)*beat,.045+(.012*k),k*.12-.18)
    # Circular stereo ambience carries the tail into the next loop rather than truncating it.
    dry=x.copy()
    for secs,gain in [(.113,.12),(.197,.09),(.307,.055),(.431,.035)]:
        x+=np.roll(dry[:,::-1],round(secs*SR),axis=0)*gain
    save(name,x,'大厅主题' if mode=='lobby' else '对战主题' if mode=='battle' else '紧张主题',.40 if mode=='lobby' else .43,True,bpm=bpm,bars=bars,loop=True)

OUT.mkdir(parents=True,exist_ok=True)
effects()
music('Music/Lobby_Loop.wav',104,32,'lobby')
music('Music/Battle_Loop.wav',128,48,'battle')
music('Music/Tension_Loop.wav',128,16,'tension')
arena_pickups()
(OUT/'audio_manifest.json').write_text(json.dumps({'sampleRate':SR,'bitDepth':16,'source':'Original procedural synthesis; no external samples or model calls','assets':records},ensure_ascii=False,indent=2),encoding='utf-8')
for p in [OUT]+list(OUT.rglob('*')):
    if p.is_dir() and not Path(str(p)+'.meta').exists():Path(str(p)+'.meta').write_text('fileFormatVersion: 2\nguid: '+uuid.uuid4().hex+'\nfolderAsset: yes\nDefaultImporter:\n  externalObjects: {}\n  userData:\n  assetBundleName:\n  assetBundleVariant:\n',encoding='utf-8')
print('Generated',len(records),'WAV assets.',flush=True)
