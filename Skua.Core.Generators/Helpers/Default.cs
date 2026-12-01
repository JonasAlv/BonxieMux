using System;
using System.Collections.Generic;

namespace Skua.Core.Generators;

internal static class Default
{
    public static readonly string DefaultString = "default";

    public static string Get(string? typeName)
    {
        return DefaultString;
    }
}