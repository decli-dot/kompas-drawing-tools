using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace KompasDrawingTools;

// Earlier releases wrote the sample library to personal settings. Identify
// exact copies, including all conditions and levels. Never remove by name.
// The original 13 variants live in the test project only.
internal static class LegacyTemplates
{
    private static readonly HashSet<string> Stock = new HashSet<string>(StringComparer.Ordinal)
    {
        "W5ryMxjxdxC+7IJUSLoDHmPEJ4FSlNQrp6L3UzTRDJE=",
        "HcW3hUnHHDrEvDMYxhspGfVRoxu7RXDJV8eEGFr10hI=",
        "kgeITyInbCL7eSMkZIRwenIqmdYezwZugxxwn0oVGfE=",
        "X4uggqNQ4zE4Z55U/X4lNdGVaq8xmArsDU+Akza4BjM=",
        "f9NFomk0VburnnQAy6PuaQ4k8VOurImnqo1QhxaPVIs=",
        "SWXTRPYdN27N+bOX6bzawBQUIG0s/RnEOnlFkUNZ5BU=",
        "P5mMr8OeOe6MDgAZUbt0zlfeZgUCCGer6GSOwuWjg90=",
        "gfkcAh55mVaOAaAl3txzKj1whsp5Q0SNNVcm4zGgel0=",
        "8ZgM8sPJN6Za5sh4uUNMH7xFqMIxbEW9eCUgskFkpI4=",
        "M5ZMZcMCfJczVcHZlt/sL+JUczV3oy9W+tvrvk9nO+0=",
        "hFleMzLzLpLAo/Ad7d5cW2bSkDm+erbTaz0yK8tuV6E=",
        "OdfU2m7QJcOw1vk4Sw+0wQCi4LuMAcxcZkVnLFNe87o=",
        "UUk1bRQXG/6ADEo5yLFBvpJ8sGyMq0JL8tlKnHyqyBk=",
        // Earlier edge and reference wording, including the original sheet variant.
        "Pb1Q85JNnOSwXmAwiGrtX9hD8I7zPXm388w1sIOsFOA=",
        "lOiWmS/RvkPIRdI+sAaPL6X3yksNvVlBGGf3qO4+BaU=",
        "wEaCApO8M/evbtKntSCstXZg5wOmySkaB1C8YGHd9QU=",
        "VNAicAzuTwMp+Q8X79Plb3dGSVoZin5DDsJ2L8AMxk8=",
        "wDABkj2z7opt6k0mjcfgCp7DKmOmRna1zjuuoVdk9X8=",
        "AmgquXnedDUORnMyzmH4WDlOMYT04n04eGF3WF5YlMw=",
        "ZxSNGDUZL/j4TEBjwchV9umuLMdEOvDUWsL9lyM3ls4=",
        "SUT08xensdV6Apx20lJ3b+5y0Hh7IKZfY9KjlRI4LCw=",
        "BclwW+97kSFcAuMeYjpUBcKcVMUgDdvsSgONchAYDhM=",
        "gtvWWdTSw+6eon0P+6kMmp9XW+oiSXRw5gfLTO6sV0g=",
    };

    internal static bool IsStock(DemandTemplate t)
    {
        var scope = t.Scope;
        var fields = new List<string?> { t.Name, scope?.Product, scope?.Type, scope?.Weld, scope?.Steel, scope?.Category };
        foreach (var e in t.Contents)
        {
            fields.Add(e.Level.ToString(CultureInfo.InvariantCulture));
            fields.Add(e.Numbered.ToString());
            fields.Add(e.Steel);
            fields.Add(e.Category);
            fields.Add(e.Text);
        }
        using var sha = SHA256.Create();
        return Stock.Contains(Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(string.Join("\u001f", fields)))));
    }
}
