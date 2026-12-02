using Skua.App.Avalonia.ViewModels.CoreBotsOptions;
using Skua.Core.Interfaces;
using Skua.Core.Models.Skills;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using Xunit;

namespace Skua.Tests;

public sealed class AppAvaloniaTests
{
    [Fact]
    public void CBOClassSelectViewModel_SetValuesHandlesMalformedBoolGracefully()
    {
        CBOClassSelectViewModel vm = new(CreateNoOp<IScriptInventory>(), CreateStubAdvancedSkills(), CreateNoOp<IScriptPlayer>());
        Dictionary<string, string> values = new()
        {
            ["SoloClassSelect"] = "Void Highlord",
            ["SoloEquipCheck"] = "not-a-bool",
            ["SoloModeSelect"] = "Atk"
        };

        vm.SetValues(values);

        Assert.Equal("Void Highlord", vm.Solo.SelectedClass);
        Assert.False(vm.Solo.UseEquipment);
        Assert.Equal(ClassUseMode.Atk, vm.Solo.SelectedUseMode);
        Assert.Contains("Void Highlord", vm.PlayerClasses);
    }

    [Fact]
    public void CBOClassSelectViewModel_SaveAndSetValuesRoundTrip()
    {
        CBOClassSelectViewModel writer = new(CreateNoOp<IScriptInventory>(), CreateStubAdvancedSkills(), CreateNoOp<IScriptPlayer>());
        writer.Boss.SelectedClass = "Legion Revenant";
        writer.Boss.UseEquipment = true;
        writer.Boss.SelectedUseMode = ClassUseMode.Def;

        StringBuilder sb = new();
        writer.Save(sb);

        Dictionary<string, string> parsed = new();
        foreach (string line in sb.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries))
        {
            int idx = line.IndexOf(": ", StringComparison.Ordinal);
            if (idx > 0)
                parsed[line[..idx]] = line[(idx + 2)..];
        }

        CBOClassSelectViewModel reader = new(CreateNoOp<IScriptInventory>(), CreateStubAdvancedSkills(), CreateNoOp<IScriptPlayer>());
        reader.SetValues(parsed);

        Assert.Equal("Legion Revenant", reader.Boss.SelectedClass);
        Assert.True(reader.Boss.UseEquipment);
        Assert.Equal(ClassUseMode.Def, reader.Boss.SelectedUseMode);
    }

    private static IAdvancedSkillContainer CreateStubAdvancedSkills()
    {
        NoOpDispatchProxy proxy = (NoOpDispatchProxy)(object)DispatchProxy.Create<IAdvancedSkillContainer, NoOpDispatchProxy>();
        proxy.Overrides[nameof(IAdvancedSkillContainer.LoadedSkills)] = new List<AdvancedSkill>();
        proxy.Overrides[nameof(IAdvancedSkillContainer.GetAvailableClassModes)] = new Dictionary<string, List<string>>();
        return (IAdvancedSkillContainer)proxy;
    }

    private static T CreateNoOp<T>() where T : class =>
        DispatchProxy.Create<T, NoOpDispatchProxy>();

    public class NoOpDispatchProxy : DispatchProxy
    {
        public Dictionary<string, object?> Overrides { get; } = new();

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod is null)
                return null;

            string key = targetMethod.Name.StartsWith("get_", StringComparison.Ordinal)
                ? targetMethod.Name[4..]
                : targetMethod.Name;
            if (Overrides.TryGetValue(key, out object? val))
                return val;

            Type ret = targetMethod.ReturnType;
            return ret.IsValueType && ret != typeof(void) ? Activator.CreateInstance(ret) : null;
        }
    }
}
