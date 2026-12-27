using System.Text.RegularExpressions;
using Prybar.Core.Models;
using Prybar.Native.Zword;

namespace Prybar.Native;

/// <summary>Names that Ghidra and zword make from the address of a function. The function has another one in the next build.</summary>
public static partial class EngineNames
{
    /// <summary>Whether the engine made the name up. Results from before Prybar knew the names of exception handlers do not say so.</summary>
    public static bool IsMadeUp(NativeFunction function)
    {
        ArgumentNullException.ThrowIfNull(function);
        return function.IsGeneratedName || IsMadeUp(function.Name, function.EntryAddress) || function.FullName is { } name && IsMadeUp(name, function.EntryAddress);
    }

    /// <param name="name">With or without its class.</param>
    /// <param name="address">Of the function. When it is known, <c>sub_add</c> is no name from an address.</param>
    public static bool IsMadeUp(string name, string? address)
    {
        if (IsHandler(name) || PartOfSwitch().IsMatch(name))
            return true;
        return FromAddress().Match(name) is { Success: true } match
            && (!ZwordSweepParser.TryParseAddress(address, out var known) || ZwordSweepParser.TryParseAddress("0x" + match.Groups["address"].Value, out var named) && named == known);
    }

    /// <inheritdoc cref="IsMadeUp(string, string?)"/>
    public static bool IsMadeUp(string name) => IsMadeUp(name, null);

    /// <summary>Whether this is the part of a function that handles an exception. Ghidra does not mark its name as made up.</summary>
    public static bool IsHandler(string name) => Handler().IsMatch(name);

    /// <summary>Ghidra writes <c>_</c> before a name when the code uses its place in another size.</summary>
    [GeneratedRegex(@"(?:^|::)_{0,2}(?:FUN|sub)_(?<address>[0-9A-Fa-f]+)\z", RegexOptions.CultureInvariant)]
    private static partial Regex FromAddress();

    [GeneratedRegex(@"(?:^|::)(?:Catch|Catch_All|Unwind)@[0-9A-Fa-f]+\z", RegexOptions.CultureInvariant)]
    private static partial Regex Handler();

    /// <summary>A jump of a <c>switch</c> that Ghidra took for a function: <c>switchD_00401a2b::caseD_1</c>.</summary>
    [GeneratedRegex(@"(?:^|::)(?:switchD_[0-9A-Fa-f]+(?:::\w+)?|caseD_[0-9A-Fa-f]+)\z", RegexOptions.CultureInvariant)]
    private static partial Regex PartOfSwitch();
}
