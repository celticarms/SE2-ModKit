using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using SE2ML;

string output=Path.GetFullPath(args.Single());
var asm=typeof(IMod).Assembly;
var docs=XDocument.Load(Path.ChangeExtension(asm.Location,".xml")).Descendants("member")
    .ToDictionary(e=>e.Attribute("name")!.Value,e=>Regex.Replace(e.Element("summary")?.Value.Trim()??"",@"\s+"," "));
string TypeName(Type t){
    if(t.IsArray)return TypeName(t.GetElementType()!)+"[]";
    if(t.IsByRef)return TypeName(t.GetElementType()!);
    if(Nullable.GetUnderlyingType(t) is {} value)return TypeName(value)+"?";
    if(t.IsGenericType)return t.Name.Split('`')[0]+"<"+string.Join(", ",t.GetGenericArguments().Select(TypeName))+">";
    return t.FullName switch{
        "System.Void"=>"void","System.Int32"=>"int","System.Int64"=>"long","System.String"=>"string",
        "System.Boolean"=>"bool","System.Object"=>"object","System.Single"=>"float","System.Double"=>"double",
        "System.Byte"=>"byte","System.Decimal"=>"decimal",_=>t.Name};
}
string XmlType(Type t){
    if(t.IsArray)return XmlType(t.GetElementType()!)+"[]";
    if(t.IsByRef)return XmlType(t.GetElementType()!)+"@";
    if(t.IsGenericParameter)return (t.DeclaringMethod==null?"`":"``")+t.GenericParameterPosition;
    string name=(t.FullName??t.Name).Replace('+','.');
    if(t.IsGenericType)return name.Split('`')[0]+"{"+string.Join(",",t.GetGenericArguments().Select(XmlType))+"}";
    return name;
}
string Method(MethodBase m){
    string prefix=m.IsStatic?"static ":"";
    string name=m is MethodInfo info?TypeName(info.ReturnType)+" "+info.Name:TypeName(m.DeclaringType!);
    if(m.IsGenericMethod)name+="<"+string.Join(", ",m.GetGenericArguments().Select(TypeName))+">";
    return prefix+name+"("+string.Join(", ",m.GetParameters().Select(p=>
        (p.IsOut?"out ":p.ParameterType.IsByRef?"ref ":"")+TypeName(p.ParameterType)+" "+p.Name+
        (p.IsOptional?" = "+(p.DefaultValue switch{null=>"default",string s=>JsonSerializer.Serialize(s),bool b=>b?"true":"false",_=>p.DefaultValue.ToString()}):"")))+")";
}
var types=asm.GetExportedTypes().OrderBy(t=>t.Name).Select(t=>{
    var name=t.FullName!.Replace('+','.');
    var rows=new List<object>();
    foreach(var member in t.GetMembers(BindingFlags.DeclaredOnly|BindingFlags.Public|BindingFlags.Instance|BindingFlags.Static|BindingFlags.NonPublic).OrderBy(m=>m.Name)){
        string id,signature,kind;
        switch(member){
            case MethodBase m when (m.IsPublic || t==typeof(SE2Mod)&&m.IsFamily) && (!m.IsSpecialName||m.IsConstructor):
                if(m.Name is "Deconstruct" or "Equals" or "GetHashCode" or "ToString" or "<Clone>$")continue;
                var parameters=m.GetParameters();
                id="M:"+name+"."+(m.IsConstructor?"#ctor":m.Name)+(m.IsGenericMethod?"``"+m.GetGenericArguments().Length:"");
                if(parameters.Length>0)id+="("+string.Join(",",parameters.Select(p=>XmlType(p.ParameterType)))+")";
                signature=(m.IsFamily?"protected ":"")+Method(m);
                kind=m.IsConstructor?"Constructor":"Method";break;
            case PropertyInfo p when p.GetMethod?.IsPublic==true:
                id="P:"+name+"."+p.Name;kind="Property";
                signature=(p.GetMethod.IsStatic?"static ":"")+TypeName(p.PropertyType)+" "+p.Name+" { get;"+(p.SetMethod?.IsPublic==true?(p.SetMethod.ReturnParameter.GetRequiredCustomModifiers().Contains(typeof(System.Runtime.CompilerServices.IsExternalInit))?" init;":" set;"):"")+" }";break;
            case EventInfo e when e.AddMethod?.IsPublic==true:
                id="E:"+name+"."+e.Name;kind="Event";signature="event "+TypeName(e.EventHandlerType!)+" "+e.Name;break;
            case FieldInfo f when f.IsPublic && !f.IsSpecialName:
                id="F:"+name+"."+f.Name;kind="Field";signature=TypeName(f.FieldType)+" "+f.Name;break;
            default:continue;
        }
        rows.Add(new {kind,signature,summary=docs.GetValueOrDefault(id,"")});
    }
    return new {name=TypeName(t),kind=t.IsEnum?"enum":t.IsInterface?"interface":t.IsValueType?"struct":"class",
        summary=docs.GetValueOrDefault("T:"+name,""),rows};
}).ToArray();
var examples=Directory.GetDirectories(Path.Combine(output,"Examples")).Order().Select(dir=>new{
    name=Path.GetFileName(dir),code=File.ReadAllText(Path.Combine(dir,"Mod.cs"))}).ToArray();
var data=JsonSerializer.Serialize(new{version=ScriptingApi.Version.ToString(),types,examples});
File.WriteAllText(Path.Combine(output,"API.html"),File.ReadAllText("SE2SDK/Reference/index.html").Replace("/*MODEL*/",data));
Console.WriteLine($"API reference: {types.Length} types, {types.Sum(t=>t.rows.Count)} entries and {examples.Length} examples.");
