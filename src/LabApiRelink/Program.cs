using Mono.Cecil.Cil;
using Mono.Cecil;

if (args.Length != 3)
    throw new ArgumentException("Expected Managed, dependency and plugin directories.");
var resolver = new DefaultAssemblyResolver();
var dirs = args.Select(Path.GetFullPath).ToArray();
foreach (var dir in dirs)
    resolver.AddSearchDirectory(dir);
var rp = new ReaderParameters
{
    AssemblyResolver = resolver,
    InMemory = true
};
var mods = Directory.GetFiles(dirs[0], "*.dll").Select(p => AssemblyDefinition.ReadAssembly(p, rp)).ToArray();
var all = mods.SelectMany(m => m.MainModule.GetTypes()).Where(t => !t.IsNested).ToLookup(t => t.FullName);
var byname = all.SelectMany(g => g).ToLookup(t => t.Name);
foreach (var n in new[]
{
    "RueI",
    "UltimateHUD",
    "Talky",
    "ProjectMER",
    "SwiftArcade",
    "FrikanUtils"
})
{
    var path = dirs.Select(d => Path.Combine(d, n + ".dll")).First(File.Exists);
    var original = File.ReadAllBytes(path);
    var fingerprints = new[]
    {
        "FrikanUtils=907C39A34DB8BF1BD6296064B22E36225C9FB00A9C8064AA89B80364C6245FB6",
        "ProjectMER=2091A7D44BC3D09EBC7764BCD4B16BA5C7219149EABD82285511D81DADC4B150",
        "RueI=F85E57C460395507986A2FF8F011F9B7FC93ED3651444251B68D7F2880AFDEFF",
        "SwiftArcade=1B624D36BCCFC1F0F16C761AD53FE600EEDEE9CED916DE83B6A82EA73D649F11",
        "Talky=7A10ABFA9B4A7D41A60F1C9E300955CC213414D577F0FCD8CC11CA29FFE13AC0",
        "UltimateHUD=809D480F89BEB7C3F522323EA1DBC922F5C8537097E968C8FE18C719CE7830F8"
    };
    if (!fingerprints.Contains(n + "=" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(original))))
        throw new InvalidOperationException("Unexpected source plugin: " + n);
    using var src = AssemblyDefinition.ReadAssembly(new MemoryStream(original), rp);
    var m = src.MainModule;
    var orig = m.GetTypeReferences().Where(t => t.DeclaringType == null && t.Scope.Name is "Assembly-CSharp" or "Assembly-CSharp-firstpass" or "LabApi" or "Mirror").ToList();
    var missing = new List<string>();
    foreach (var t in orig)
    {
        var group = all[t.FullName].ToList();
        var found = group.FirstOrDefault(x => x.Module.Assembly.Name.Name == t.Scope.Name) ?? group.FirstOrDefault();
        if (found == null)
        {
            var matches = byname[t.Name].ToList();
            if (matches.Count == 1)
            {
                found = matches[0];
                Console.WriteLine("move " + t.FullName + " to " + found.FullName);
                t.Namespace = found.Namespace;
            }
            else
            {
                missing.Add(t.FullName);
                continue;
            }
        }

        var scope = found.Module.Assembly.Name;
        var reference = m.AssemblyReferences.FirstOrDefault(a => a.Name == scope.Name);
        if (reference == null)
        {
            reference = AssemblyNameReference.Parse(scope.FullName);
            m.AssemblyReferences.Add(reference);
        }

        t.Scope = reference;
    }

    missing.RemoveAll(x => n == "ProjectMER" && (x is "MapGeneration.Distributors.StructurePositionSync" or "LabApi.Events.EventManager"));
    if (missing.Count > 0)
        throw new InvalidOperationException(n + " unresolved: " + string.Join(" ", missing));
    foreach (var ar in m.AssemblyReferences.Where(a => a.Name == "LabApi"))
        ar.Version = mods.Single(a => a.Name.Name == "LabApi").Name.Version;
    foreach (var ca in m.GetTypes().Cast<ICustomAttributeProvider>().Concat(m.GetTypes().SelectMany(t => t.Methods)).SelectMany(x => x.CustomAttributes).Where(x => x.AttributeType.Name is "HarmonyPatch" or "CommandHandlerAttribute"))
    {
        for (int k = 0; k < ca.ConstructorArguments.Count; k++)
        {
            var arg = ca.ConstructorArguments[k];
            if (arg.Value is TypeReference tr && tr.Scope?.Name == "Assembly-CSharp" && all[tr.FullName].FirstOrDefault()is { } newType)
                ca.ConstructorArguments[k] = new CustomAttributeArgument(arg.Type, m.ImportReference(newType));
        }
    }

    var adapter = new TypeDefinition("Compatibility", "Sl15", TypeAttributes.Abstract | TypeAttributes.Sealed | TypeAttributes.NotPublic, m.TypeSystem.Object);
    var methods = m.GetTypes().SelectMany(t => t.Methods).Where(x => x.HasBody).ToArray();
    m.Types.Add(adapter);
    MethodDefinition Bridge(TypeReference result, params TypeReference[] args)
    {
        var b = new MethodDefinition("Adapt" + adapter.Methods.Count, MethodAttributes.Static | MethodAttributes.Assembly, result);
        foreach (var arg in args)
            b.Parameters.Add(new ParameterDefinition(arg));
        adapter.Methods.Add(b);
        b.Body.InitLocals = true;
        return b;
    }

    foreach (var method in methods)
    {
        var body = method.Body;
        var il = body.GetILProcessor();
        if ((method.DeclaringType.Name is "SerializableLocker" or "SerializableWorkstation") && method.Name == "SpawnOrUpdateObject" && body.Variables.Any(v => v.VariableType.Name == "StructurePositionSync"))
        {
            bool locker = method.DeclaringType.Name == "SerializableLocker";
            if (!body.Instructions.Any(i => i.Offset == (locker ? 0x85 : 0x76) && i.Operand.ToString().Contains("StructurePositionSync")))
                throw new Exception("Unknown workstation implementation");
            foreach (var i in body.Instructions.Where(i => i.Offset >= (locker ? 0x7d : 0x73) && i.Offset < (locker ? 0xd2 : 0xb9)))
            {
                i.OpCode = OpCodes.Nop;
                i.Operand = null;
            }

            body.Variables[3].VariableType = m.TypeSystem.Object;
        }

        foreach (var ins in body.Instructions.ToList())
        {
            if (ins.OpCode == OpCodes.Ldsfld && ins.Operand is FieldReference fieldRef && fieldRef.DeclaringType.Name == "LabApiProperties" && fieldRef.Name == "CompiledVersion")
            {
                ins.OpCode = OpCodes.Ldstr;
                ins.Operand = (string)all[fieldRef.DeclaringType.FullName].Single().Fields.Single(x => x.Name == fieldRef.Name).Constant;
            }

            if (ins.Operand is not MethodReference mr)
                continue;
            var type = mr.DeclaringType;
            string name = mr.Name;
            if (type.Namespace == "LabApi.Events.Handlers" && (name.StartsWith("add_") || name.StartsWith("remove_")))
            {
                var evt = all[type.FullName].Single().Fields.SingleOrDefault(f => f.Name == name.Split('_', 2)[1]);
                if (evt == null)
                {
                    Console.WriteLine("Missing " + name);
                    continue;
                }

                var op = all[evt.FieldType.GetElementType().FullName].Single().Methods.Single(x => x.Name == (name.StartsWith("add_") ? "op_Addition" : "op_Subtraction"));
                var call = m.ImportReference(op);
                call.DeclaringType = m.ImportReference(evt.FieldType);
                var field = m.ImportReference(evt);
                var b = Bridge(m.TypeSystem.Void, mr.Parameters[0].ParameterType);
                var g = b.Body.GetILProcessor();
                g.Emit(OpCodes.Ldsfld, field);
                g.Emit(OpCodes.Ldarg_0);
                g.Emit(OpCodes.Call, call);
                g.Emit(OpCodes.Stsfld, field);
                g.Emit(OpCodes.Ret);
                ins.Operand = b;
            }
            else if (type.FullName == "LabApi.Events.EventManager" && name == "InvokeEvent" && mr is GenericInstanceMethod ev)
            {
                var arg = ev.GenericArguments.Single();
                var def = all["LabApi.Events.LabEventHandler`1"].Single();
                var handler = new GenericInstanceType(m.ImportReference(def));
                handler.GenericArguments.Add(arg);
                var invoke = m.ImportReference(def.Methods.Single(x => x.Name == "Invoke"));
                invoke.DeclaringType = handler;
                var b = Bridge(m.TypeSystem.Void, handler, arg);
                var g = b.Body.GetILProcessor();
                var end = g.Create(OpCodes.Ret);
                g.Emit(OpCodes.Ldarg_0);
                g.Emit(OpCodes.Brfalse_S, end);
                g.Emit(OpCodes.Ldarg_0);
                g.Emit(OpCodes.Ldarg_1);
                g.Emit(OpCodes.Callvirt, invoke);
                g.Append(end);
                ins.Operand = b;
            }
            else if (type.Name == "Player" && name == "get_CurrentSpectators" && mr.ReturnType.Name == "List`1")
            {
                var getter = m.ImportReference(all[type.FullName].Single().Methods.Single(x => x.Name == name));
                var b = Bridge(mr.ReturnType, type);
                var g = b.Body.GetILProcessor();
                var ctor = new MethodReference(".ctor", m.TypeSystem.Void, mr.ReturnType)
                {
                    HasThis = true
                };
                var enumerable = new GenericInstanceType(getter.ReturnType.GetElementType());
                enumerable.GenericArguments.Add(mr.ReturnType.GetElementType().GenericParameters[0]);
                ctor.Parameters.Add(new ParameterDefinition(enumerable));
                g.Emit(OpCodes.Ldarg_0);
                g.Emit(OpCodes.Callvirt, getter);
                g.Emit(OpCodes.Newobj, ctor);
                g.Emit(OpCodes.Ret);
                ins.OpCode = OpCodes.Call;
                ins.Operand = b;
            }
            else if (type.Name == "PrimitiveObjectToy" && (name == "set_Type" || name == "set_NetworkPrimitiveType"))
            {
                ins.Operand = m.ImportReference(all[type.FullName].Single().Methods.Single(x => x.Name == name));
            }
            else if (type.Name == "AnimatedCharacterModel" && name == "TryGetSubcontroller" && mr is GenericInstanceMethod gm)
            {
                var util = byname["CharacterModelUtils"].Single().Methods.Single(x => x.Name == name && x.Parameters[0].ParameterType.Name == "CharacterModel");
                var call = new GenericInstanceMethod(m.ImportReference(util));
                call.GenericArguments.Add(gm.GenericArguments[0]);
                ins.OpCode = OpCodes.Call;
                ins.Operand = call;
            }
            else if (type.Name == "ExplosionDamageHandler" && name == ".ctor" && mr.Parameters.Count == 5)
            {
                var ctor = m.ImportReference(all[type.FullName].Single().Methods.Single(x => x.Name == name && x.Parameters.Count == 6));
                var b = Bridge(type, mr.Parameters.Select(p => p.ParameterType).ToArray());
                var g = b.Body.GetILProcessor();
                b.Body.Variables.Add(new VariableDefinition(mr.Parameters[0].ParameterType));
                foreach (var p in b.Parameters)
                {
                    g.Emit(OpCodes.Ldarg, p);
                    if (p.Index == 0)
                        g.Emit(OpCodes.Ldloc_0);
                }

                g.Emit(OpCodes.Newobj, ctor);
                g.Emit(OpCodes.Ret);
                ins.OpCode = OpCodes.Call;
                ins.Operand = b;
            }
            else if (type.Name == "LockerChamber" && name == "SpawnItem" && mr.Parameters.Count == 2)
            {
                var method15 = all[type.FullName].Single().Methods.Single(x => x.Name == name && x.Parameters.Count == 3);
                il.InsertBefore(ins, il.Create(OpCodes.Ldc_I4_0));
                ins.Operand = m.ImportReference(method15);
            }
        }
    }

    m.Write(path);
}

foreach (var n in new[]
{
    "RueI",
    "UltimateHUD",
    "Talky",
    "ProjectMER",
    "SwiftArcade",
    "FrikanUtils"
})
{
    var path = dirs.Select(d => Path.Combine(d, n + ".dll")).First(File.Exists);
    using var src = AssemblyDefinition.ReadAssembly(path, rp);
    var m = src.MainModule;
    var failures = new List<string>();
    foreach (var mr in m.GetMemberReferences().Where(x => x.DeclaringType?.Scope?.Name is "Northwood.SCPSL" or "Assembly-CSharp" or "Assembly-CSharp-firstpass" or "LabApi" or "DigitalDust" or "Mirror"))
    {
        try
        {
            if (mr.Resolve() == null)
                failures.Add(mr.FullName);
        }
        catch
        {
            failures.Add(mr.FullName);
        }
    }

    if (failures.Count > 0)
        throw new InvalidOperationException(n + " unresolved members: " + string.Join(", ", failures));
    Console.WriteLine(n + " linked");
}
