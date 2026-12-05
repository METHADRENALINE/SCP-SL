using System;
using System.Linq;
using System.Reflection;
using RueI.API.Elements;
using RueI.API.Parsing;

namespace Methadrenaline.Server;

internal class PositionedHudElement : Element
{
    private static readonly ConstructorInfo Constructor = typeof(ParsedData)
        .GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic).Single();
    private static readonly Type Offset = Constructor.GetParameters()[1].ParameterType;
    private static readonly Type Modifications = Constructor.GetParameters()[2].ParameterType;
    private readonly ParsedData data;

    internal PositionedHudElement(float baseline, string content) : base(baseline)
    {
        ZIndex = 20;
        data = (ParsedData)Constructor.Invoke(new[] { (object)content,
            Activator.CreateInstance(Offset)!, Activator.CreateInstance(Modifications)! });
    }

    protected override ParsedData GetParsedData(ReferenceHub hub) => data;
}

internal sealed class SiteMapElement(string content) : PositionedHudElement(875, content) { }
