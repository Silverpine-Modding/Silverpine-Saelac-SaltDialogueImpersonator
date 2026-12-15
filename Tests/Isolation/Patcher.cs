using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

public static class Patcher
{
    public static IEnumerable<string> TargetDLLs => new[] { "UnityEngine.CoreModule.dll" };

    public static void Patch(AssemblyDefinition assembly)
    {
        if (!File.Exists("impersonator-test.instance"))
            throw new InvalidOperationException("A disposable game copy is required.");
        string profile = Directory.CreateDirectory("TestData").FullName;
        var getter = assembly.MainModule.Types.Single(t => t.FullName == "UnityEngine.Application")
            .Methods.Single(m => m.Name == "get_persistentDataPath");
        getter.ImplAttributes = MethodImplAttributes.IL | MethodImplAttributes.Managed;
        getter.Body = new MethodBody(getter);
        getter.Body.Instructions.Add(Instruction.Create(OpCodes.Ldstr, profile));
        getter.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
    }
}
