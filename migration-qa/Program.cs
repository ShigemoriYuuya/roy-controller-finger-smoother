using System;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using FingerSmootherGui;

var method = typeof(ConfigStorage).Assembly.GetType("FingerSmootherGui.PreviewImport")!
    .GetMethod("Copy", BindingFlags.NonPublic | BindingFlags.Static)!;
var dir = Directory.CreateTempSubdirectory("RoyMigration-").FullName;
var src = Path.Combine(dir, "source.json");
var dest = Path.Combine(dir, "dest.json");
bool Copy(MessageBoxResult choice, string? path) {
    Func<ConfigJsonModel,MessageBoxResult> ask = _ => choice;
    try {return (bool)method.Invoke(null, [path,dest,ask])!;}
    catch(TargetInvocationException e) {throw e.InnerException!;}
}
void Check(bool ok,string name) {
    if(!ok) throw new Exception(name);
    Console.WriteLine("PASS " + name);
}
var model = ConfigStorage.CreateDefault();
model.Language="ja";
model.MasterEnabled=false;
model.LinkLeftRight=false;
model.Presets.Add(UserPresetModel.FromConfig("小指テスト",model));
model.ActivePresetId="user:小指テスト";
model.Right.Pinky.Beta=7.75f;
string json=JsonSerializer.Serialize(model);
File.WriteAllText(src,json);
Check(!Copy(MessageBoxResult.Cancel,src) && !File.Exists(dest),"cancel");
Check(Copy(MessageBoxResult.Yes,src) && File.ReadAllText(dest)==json && File.ReadAllText(src)==json,"exact copy, master OFF, asymmetric, JA preset and unsaved variation");
File.WriteAllText(src,"{");
Check(Copy(MessageBoxResult.Yes,src) && File.ReadAllText(dest)==json,"existing destination");
File.Delete(dest);
foreach(var bad in new[]{"{", "{}",json.Replace("7.75","99"),json.Replace("\"schemaVersion\":2","\"schemaVersion\":9"),json.Insert(1,"\"masterEnabled\":true,")}) {
    File.WriteAllText(src,bad);
    try { Copy(MessageBoxResult.Yes,src); throw new Exception("accepted invalid"); }
    catch(JsonException) {Check(!File.Exists(dest),"reject invalid");}
}
File.WriteAllText(src,json);
using(var locked = File.Open(src,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){
    try {Copy(MessageBoxResult.Yes,src);throw new Exception("read locked");}
    catch(IOException){Check(!File.Exists(dest),"locked");}
}
Check(Copy(MessageBoxResult.No,src) && File.ReadAllText(src)==json && File.ReadAllText(dest)!=json,"fresh");
File.Delete(dest);
Check(Copy(MessageBoxResult.Yes,null),"new user");
File.Delete(dest);
File.Delete(src);
Directory.Delete(dir);
if(args.Length == 1) {
    var validate = method.DeclaringType!.GetMethod("Validate",BindingFlags.Static|BindingFlags.NonPublic)!;
    Check(validate.Invoke(null,[File.ReadAllText(args[0])]) is ConfigJsonModel,"read-only compatibility check");
}
