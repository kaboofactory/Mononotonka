#nullable disable
using System;
using System.IO;
using System.Reflection;
using Mononotonka;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
/// <summary>描画デバイスなしでサンプル一覧の入力を回帰検証します。</summary>
internal static class SelectorChecks {
 const BindingFlags I = BindingFlags.Instance | BindingFlags.NonPublic;
 const BindingFlags S = BindingFlags.Static | BindingFlags.NonPublic;
 static object Pick(Type t,int n) => Activator.CreateInstance(t,I,null,new object[]{n},null);
 static void Eq(bool ok,string s){if(!ok) throw new Exception(s);}
 /// <summary>全件の遷移先と復帰時の選択位置、クリックのキャンセルを検証します。</summary>
 internal static void Run() {
  var t = typeof(GameMain).Assembly.GetType("Mononotonka.SampleSelectScene",true);
  var num = t.GetMethod("GetSampleNumber",S);
  var sel = t.GetField("_selected",I);
  var catalog = (Array)t.GetField("Samples",S).GetValue(null);
  Eq(catalog.Length==19,"19 entries");
  var last = (Rectangle)t.GetMethod("GetBox", S).Invoke(null, new object[]{catalog.Length-1});
  Eq(last.Bottom <= 648, "last option must not overlap footer");
  var pending = typeof(TonScene).GetField("_nextScene",I);
  var busy = typeof(TonScene).GetField("_isTransitioning",I);
  var sceneField=typeof(Ton).GetField("<scene>k__BackingField",I);
  var keyboard=typeof(TonInput).GetField("_currentKeyboard",I);
  var prev=typeof(TonInput).GetField("_prevKeyboard",I);
  var game=typeof(Ton).GetField("<game>k__BackingField",I);
  var mouse=typeof(TonInput).GetField("_currentMouse",I);
  var inside=typeof(TonInput).GetField("_mouseInside",I);
  var gestures=(Array)typeof(TonInput).GetField("_mouseGestures",I).GetValue(Ton.Input);
  var update=gestures.GetValue(0).GetType().GetMethod("Update");
  game.SetValue(Ton.Instance,null);
  Ton.Input.Initialize();
  var time=new GameTime();
  for(int n=1;n<=catalog.Length;n++){
   sceneField.SetValue(Ton.Instance,new TonScene());
   var picker=(IScene)Pick(t,n);
   picker.Initialize();
   Eq((int)sel.GetValue(picker)==n-1,"initial "+n);
   keyboard.SetValue(Ton.Input,new KeyboardState(Keys.Enter));
   picker.Update(time);
   var dest=(IScene)pending.GetValue(Ton.Scene);
   Eq(dest.GetType().Name=="SampleScene"+n.ToString("00"),"launch "+n);
   Eq((int)num.Invoke(null,new object[]{dest})==n,"reverse lookup "+n);
   var returned=Pick(t,(int)num.Invoke(null,new object[]{dest}));
   Eq((int)sel.GetValue(returned)==n-1,"retained "+n);
   prev.SetValue(Ton.Input,new KeyboardState(Keys.Enter));
   pending.SetValue(Ton.Scene,null);
   busy.SetValue(Ton.Scene,false);
   ((IScene)returned).Update(time);
   Eq(pending.GetValue(Ton.Scene)==null,"held Enter "+n);
   prev.SetValue(Ton.Input,default(KeyboardState));
  }
  var lastRow=(IScene)Pick(t,18);
  keyboard.SetValue(Ton.Input,new KeyboardState(Keys.Down));
  lastRow.Update(time);
  Eq((int)sel.GetValue(lastRow)==18,"navigate from right column to unpaired final row");
  keyboard.SetValue(Ton.Input,default(KeyboardState));
  var p=(IScene)Pick(t,1);
  p.Initialize();
  void Mouse(int x,int y,bool down,bool ins,bool active=true) {
   inside.SetValue(Ton.Input,ins);
   mouse.SetValue(Ton.Input,new MouseState(x,y,0,down?ButtonState.Pressed:ButtonState.Released,ButtonState.Released,ButtonState.Released,ButtonState.Released,ButtonState.Released));
   var v=gestures.GetValue(0); update.Invoke(v,new object[]{down,ins,active,false}); gestures.SetValue(v,0);
   p.Update(time);
  }
  inside.SetValue(Ton.Input,false);
  Mouse(90,130,false,true); Eq(pending.GetValue(Ton.Scene)==null,"orphan release");
  Mouse(90,130,true,true); Mouse(670,130,false,true); Eq(pending.GetValue(Ton.Scene)==null,"cross entry");
  Mouse(90,130,true,true); Mouse(90,130,false,false); Eq(pending.GetValue(Ton.Scene)==null,"offscreen release");
  Mouse(90,130,true,true); Mouse(90,130,true,true,false); Mouse(90,130,false,true); Eq(pending.GetValue(Ton.Scene)==null,"focus cancellation");
  Mouse(90,130,true,true); Mouse(90,130,false,true); Eq(pending.GetValue(Ton.Scene)?.GetType().Name=="SampleScene01","valid click");

 }
}
