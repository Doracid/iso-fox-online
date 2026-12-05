using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.UI;

// Install a local inference adapter at startup. With no adapter installed, no network request occurs.
public interface ILocalResidentDialogue
{
    Task<string> ReplyAsync(string residentId, IReadOnlyList<(string Role,string Text)> history, string message, CancellationToken cancellation);
}
public static class ResidentDialogue { public static ILocalResidentDialogue Local { get; set; } }

internal sealed partial class MarketCounter
{
    int roomKind;
    bool IsCivic=>roomKind==5 || roomKind==6;
    string Resident=>roomKind==5?"黑米粥":"埃德蒙·维萨尔";
    // Ground contact, in the cropped room painting's pixel coordinates. Keep both
    // the knees and the shadow clear of the wall benches, library ladder and desks.
    Vector2 Seat=>roomKind==5?new(244,282):new(578,294);
    bool NearSeat=>Vector2.Distance(feet,Seat)<84;
    internal Func<string,bool> Commission;
    readonly List<(string Role,string Text)> history=new();
    CancellationTokenSource pending;
    CompositionInputField input;
    Text dialogue;
    void BuildCivicHall()
    {
        clerk=visitor=null;
        balance.text=roomKind==5?"月窗下的祈祷席":"古代史阅览室";
        BuildViewport();
        Picture(hall,roomKind==5?"ChapelFullRoom":"LibraryFullRoom",0,0,HallW,HallH);
        Place(Shadow(64),Seat,.5f);
        Picture(hall,roomKind==5?"FloorWitch":"FloorEdmund",Seat.x-53,Seat.y-88,106,88);
        SetUpGuest();
        trade=ImageBox(sheet,"私人交谈",Slate,16,249,824,200).gameObject;
        Label(trade.transform,Resident,14,3,215,31,20,Paper).fontStyle=FontStyle.Bold;
        dialogue=Label(trade.transform,"",14,35,792,60,17,Paper,TextAnchor.UpperLeft);dialogue.supportRichText=false;
        var r=ImageBox(trade.transform,"输入",Paper,14,100,796,40);
        input=r.gameObject.AddComponent<CompositionInputField>();input.targetGraphic=r.GetComponent<Image>();input.textComponent=Label(r,"",8,0,780,40,17,Ink);input.textComponent.supportRichText=false;input.characterLimit=NetworkFox.GenerationDescriptionLimit;
        var placeholder=Label(r,"写下想说的话…",8,0,780,40,17,Slate);input.placeholder=placeholder;input.lineType=InputField.LineType.SingleLine;
        Action(trade.transform,"发送私聊",14,150,136,36,Wood,()=>SendDialogue());
        if(roomKind==5)Action(trade.transform,"用此描述委托 AI 变身",166,150,252,36,Wood,SubmitCommission);
        Action(trade.transform,"结束交谈",674,150,136,36,Wood,Back);trade.SetActive(false);
    }
    void OpenDialogue(){trade.SetActive(true);dialogue.text=ResidentDialogue.Local==null?"本地对话模型尚未接入。私聊不会发到房间，也不会触发生成。":"你可以开始交谈。";input.text="";input.ActivateInputField();}
    void EndDialogue(){pending?.Cancel();pending=null;history.Clear();}
    void SubmitCommission(){if(!NearSeat||roomKind!=5||pending!=null||Input.compositionString.Length!=0)return;string text=input.text.Trim();if(text.Length==0){dialogue.text="先写下想变成的角色。";return;}if(Commission?.Invoke(text)==true){input.text="";dialogue.text="已向房主提交变身委托。";}else dialogue.text="暂时不能提交，请稍后重试。";}
    async void SendDialogue(){if(pending!=null||Input.compositionString.Length!=0)return;string text=input.text.Trim();if(text.Length==0)return;
        var provider=ResidentDialogue.Local;if(provider==null){dialogue.text="本地模型未接入，消息未发送。";return;}
        var source=new CancellationTokenSource();pending=source;dialogue.text="等待本地回复…";
        try{string reply=await provider.ReplyAsync(roomKind==5?"heimeizhou":"edmund-vissar",history.ToArray(),text,source.Token);if(source.IsCancellationRequested||pending!=source)return;
            if(string.IsNullOrWhiteSpace(reply)){dialogue.text="本地模型没有返回文字。";return;}history.Add(("user",text));history.Add(("assistant",reply));while(history.Count>12)history.RemoveRange(0,2);dialogue.text=reply;input.text="";
        }catch(OperationCanceledException){}catch(Exception){if(!source.IsCancellationRequested)dialogue.text="未能取得本地回复，输入仍保留。";}finally{if(pending==source)pending=null;source.Dispose();}}
}
