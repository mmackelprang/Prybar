using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Prybar.Specification.Facts;

namespace Prybar.Specification;

/// <summary>
/// The functions of two builds of a native program, with what belongs together. The linker gives everything another address
/// in each build, so code is compared without its addresses. What lies behind an address takes its place: a text, or the
/// function there. Of other data only the use tells which one it is, so it has to be the same in all functions.
/// </summary>
internal sealed partial class NativeBuilds
{
    internal enum ReferenceKind
    {
        /// <summary>A name that was made from the address, or a number that the code uses as an address.</summary>
        Data,

        /// <summary>The engine calls what is there a function.</summary>
        Function,

        /// <summary>Written as a number that the code does not use as an address, so it can also be one that only looks like it.</summary>
        Number,
    }

    /// <summary>An address, and how it is written.</summary>
    internal readonly record struct Reference(ulong Value, ReferenceKind Kind);

    /// <summary>A token without its addresses.</summary>
    private readonly record struct Piece(int Line, string Text, IReadOnlyList<Reference> References);

    /// <summary>The first address of a program, and the first one behind it.</summary>
    internal readonly record struct AddressRange(ulong First, ulong End)
    {
        public bool Holds(ulong address) => address >= First && address < End;
    }

    /// <summary>Whether two addresses of the two builds mean the same.</summary>
    private enum Same
    {
        Yes,

        /// <summary>Nothing tells it.</summary>
        NotKnown,
        No,
    }

    /// <summary>One function in one of the builds.</summary>
    internal sealed class Function
    {
        private readonly AddressRange? _range;
        private readonly bool _hasShortTexts;
        private readonly Reference[] _references;
        private PseudocodeFile? _file;
        private readonly (int Line, int Hash)[] _hashes;
        private Dictionary<int, List<Piece>>? _lines;
        private HashSet<int>? _changed;

        /// <param name="head">Its copy.</param>
        /// <param name="range">The addresses of the program; null when they are not known.</param>
        /// <param name="hasShortTexts">Whether texts of 1 to 3 characters are a part of the code, as longer ones are.</param>
        public Function(PseudocodeFile head, AddressRange? range, bool hasShortTexts)
        {
            (Head, _range, _hasShortTexts) = (head, range, hasShortTexts);
            IsUnnamed = PseudocodeFacts.IsUnnamed(head);
            Address = NumberOf(head.Address);
            var code = new StringBuilder();
            var references = new List<Reference>();
            var lines = new List<(int Line, int Hash)>();
            var texts = new HashSet<int>();
            var size = 0;
            // Read again later where that is needed, because the tokens of a large program take much memory.
            foreach (var piece in PiecesOf(PseudocodeFile.Parse(head.Evidence, head.Text), range, hasShortTexts))
            {
                size++;
                if (TextKey(piece.Text) is { } text)
                    texts.Add(text);
                code.Append(piece.Text.Length).Append(':').Append(piece.Text);
                references.AddRange(piece.References);
                if (lines.Count > 0 && lines[^1].Line == piece.Line)
                    lines[^1] = (piece.Line, HashCode.Combine(lines[^1].Hash, piece.Text));
                else
                    lines.Add((piece.Line, piece.Text.GetHashCode(StringComparison.Ordinal)));
            }
            Code = Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes(code.ToString().AsSpan())));
            (_references, _hashes, Texts, Size) = ([.. references], [.. lines], [.. texts], size);
        }

        /// <summary>Only its head is read.</summary>
        public PseudocodeFile Head { get; }
        public bool IsUnnamed { get; }
        public ulong? Address { get; }

        /// <summary>The hash of the code without addresses.</summary>
        public string Code { get; }

        /// <summary>The hash of each text in the code.</summary>
        public IReadOnlyList<int> Texts { get; }

        /// <summary>The hash of the letters and digits of a text, because an engine can write the same text in several ways; null when it is none.</summary>
        private static int? TextKey(string piece)
        {
            var text = piece is ['\u0001', ..] ? piece : piece.EndsWith('"') ? Escape().Replace(piece[(piece.IndexOf('"', StringComparison.Ordinal) + 1)..], "") : "";
            text = string.Concat(text.Where(char.IsLetterOrDigit));
            return text.Length > 0 ? text.GetHashCode(StringComparison.Ordinal) : null;
        }

        /// <summary>The number of tokens in the code.</summary>
        public int Size { get; }

        /// <summary>The engine wrote all of its code, and no value in it is hidden.</summary>
        public bool IsWhole => !Head.IsPartial && Head.Evidence.ChangedLines.Count == 0;

        /// <summary>What has to be the same before the code is compared. A name from an address says nothing.</summary>
        public (string Name, string? Signature) Name => IsUnnamed ? ("", null) : (Head.Function, Head.Signature);

        /// <summary>The function with the same code in the other build; null when there is none, or nobody can tell which of several it is.</summary>
        public Function? Other { get; private set; }

        /// <summary>The same for all functions of both builds that have the same code and that nothing tells apart. None of them is missing.</summary>
        public object? Twins { get; set; }

        /// <summary>Whether the code of the function in the later build is not the same, or not known to be.</summary>
        public bool IsChanged { get; set; }

        /// <summary>The code is the same, but it calls a function that nobody can tell from others with the same code.</summary>
        public bool IsUnsure { get; set; }

        /// <summary>The code is still there, but nobody can tell whether it is this function or another one.</summary>
        public bool IsUncertain => Twins is not null && !IsChanged;

        public IReadOnlyList<Reference> References => _references;

        public IEnumerable<(Reference Old, Reference New)> Pair(Function other)
        {
            (Other, other.Other) = (other, this);
            return ReferencesOfBoth();
        }

        /// <summary>The addresses at the same places of both functions.</summary>
        public IEnumerable<(Reference Old, Reference New)> ReferencesOfBoth() => _references.Zip(Other!._references);

        public IEnumerable<ulong> Addresses => _references.Select(r => r.Value);

        // ── Quotes ───────────────────────────────────────────────────────────

        private PseudocodeFile File => _file ??= PseudocodeFile.Parse(Head.Evidence, Head.Text);

        private Dictionary<int, List<Piece>> Lines => _lines ??= PiecesOf(File, _range, _hasShortTexts).GroupBy(p => p.Line).ToDictionary(g => g.Key, g => g.ToList());

        /// <summary>The place of a quote, as near as possible to its line.</summary>
        public int? LineOf(string[] quote, int line) => File.LinesWith(quote).Where(l => File.Says(l, l + quote.Length - 1)).Select(l => (int?)l).MinBy(l => Math.Abs((long)l!.Value - line));

        /// <summary>The first lines of all places that have the same code as these lines of a function, whatever their addresses are.</summary>
        public IEnumerable<int> PlacesOf(Function function, int first, int count)
        {
            // Most functions do not have such lines, and then nothing is read again.
            var wanted = function._hashes.SkipWhile(l => l.Line < first).TakeWhile(l => l.Line < first + count).Select(l => (Line: l.Line - first, l.Hash)).ToArray();
            for (var i = 0; i + wanted.Length <= _hashes.Length && wanted.Length > 0; i++)
            {
                var start = _hashes[i].Line - wanted[0].Line;
                if (_hashes.AsSpan(i, wanted.Length) is var here && IsSame(here, start, wanted) && start >= File.FirstCodeLine && CodeIn(start, count).SequenceEqual(function.CodeIn(first, count)) && File.Says(start, start + count - 1))
                    yield return start;
            }

            static bool IsSame(ReadOnlySpan<(int Line, int Hash)> lines, int start, (int Line, int Hash)[] wanted)
            {
                for (var i = 0; i < wanted.Length; i++)
                {
                    if (lines[i].Hash != wanted[i].Hash || lines[i].Line - start != wanted[i].Line)
                        return false;
                }
                return true;
            }
        }

        private IEnumerable<(int Line, string Text)> CodeIn(int first, int count) =>
            Enumerable.Range(first, count).SelectMany(l => Lines.GetValueOrDefault(l) ?? []).Select(p => (p.Line - first, p.Text));

        /// <summary>The addresses in these lines.</summary>
        public IEnumerable<Reference> ReferencesIn(int first, int count) => Enumerable.Range(first, count).SelectMany(l => Lines.GetValueOrDefault(l) ?? []).SelectMany(p => p.References);

        /// <summary>The lines as a quote; null when a value in them is hidden.</summary>
        public string? QuoteOf(int first, int count)
        {
            _changed ??= [.. Head.Evidence.ChangedLines];
            return Enumerable.Range(first, count).Any(_changed.Contains) ? null : string.Join('\n', Head.Text.Split('\n').Skip(first - 1).Take(count).Select(l => l.Trim()));
        }
    }

    // ── One program or library ───────────────────────────────────────────────

    /// <summary>One program or library in both builds.</summary>
    internal sealed class Part
    {
        /// <summary>
        /// With less tokens, two different functions can easily have the same code. In the C runtime, pairs such as get_errno and
        /// get_doserrno, or fopen and _wfopen, have up to about 80.
        /// </summary>
        private const int ShortCode = 80;

        /// <summary>How often what is known about some functions is used to tell others apart.</summary>
        private const int MaxRounds = 10;

        private readonly Dictionary<ulong, Function> _oldAt;
        private readonly Dictionary<ulong, Function> _newAt;
        private readonly ulong[] _oldStarts;
        private readonly ulong[] _newStarts;
        private readonly Dictionary<ulong, Function?> _oldUsers;
        private readonly Dictionary<ulong, Function?> _newUsers;
        private readonly Dictionary<int, Function?> _oldTexts;
        private readonly Dictionary<int, Function?> _newTexts;
        private readonly Uses _oldUses = new();
        private readonly Uses _newUses = new();
        private readonly Dictionary<string, Function> _oldFiles;

        public Part(string folder, List<Function> old, List<Function> @new, bool isOtherEngine)
        {
            (Folder, Old, New, IsOtherEngine) = (folder, old, @new, isOtherEngine);
            (_oldAt, _newAt) = (ByAddress(old), ByAddress(@new));
            (_oldStarts, _newStarts) = ([.. _oldAt.Keys.Order()], [.. _newAt.Keys.Order()]);
            (_oldUsers, _newUsers) = (UsersOf(old, f => f.Addresses.Where(a => a != f.Address)), UsersOf(@new, f => f.Addresses.Where(a => a != f.Address)));
            (_oldTexts, _newTexts) = (UsersOf(old, f => f.Texts), UsersOf(@new, f => f.Texts));
            _oldFiles = old.ToDictionary(f => f.Head.Evidence.File, StringComparer.Ordinal);
            if (!isOtherEngine)
                Compare();
        }

        /// <summary>The path of its copies, with the last <c>/</c>.</summary>
        public string Folder { get; }
        public IReadOnlyList<Function> Old { get; }
        public IReadOnlyList<Function> New { get; }

        /// <summary>Another engine wrote the later pseudocode. It writes the same code in another way, so nothing was compared.</summary>
        public bool IsOtherEngine { get; }

        public Function? OldFile(string file) => _oldFiles.GetValueOrDefault(file);

        private static Dictionary<ulong, Function> ByAddress(List<Function> functions)
        {
            var all = new Dictionary<ulong, Function>();
            foreach (var function in functions.Where(f => f.Address is not null))
                all.TryAdd(function.Address!.Value, function);
            return all;
        }

        private void Compare()
        {
            var later = New.GroupBy(f => (f.Name, f.Code)).ToDictionary(g => g.Key, g => g.ToList());
            var open = new List<Group>();
            foreach (var same in Old.GroupBy(f => (f.Name, f.Code)))
            {
                if (!later.TryGetValue(same.Key, out var others))
                    continue;
                if (same.ToList() is [var one] && others is [var other] && (!one.IsUnnamed || one.Size >= ShortCode))
                    Pair(one, other);
                else
                    open.Add(new Group([.. same], others));
            }
            for (var round = 0; round < MaxRounds && open.Count > 0; round++)
            {
                var known = open.Sum(o => o.Old.Count);
                foreach (var group in open)
                    TellApart(group);
                open.RemoveAll(o => o.Old.Count == 0 || o.New.Count == 0);
                if (open.Sum(o => o.Old.Count) == known)
                    break;
            }
            open.RemoveAll(o => o.Old.Count > o.New.Count);
            foreach (var group in open)
            {
                var twins = new object();
                foreach (var function in group.Old.Concat(group.New))
                    function.Twins = twins;
            }
            // Now it is known what each address means.
            foreach (var group in open)
                FindChangesIn(group.Old, group.New);
            foreach (var function in Old.Where(f => f.Twins is null))
            {
                var found = function.Other is null ? [Same.No] : function.ReferencesOfBoth().Select(r => Compare(r.Old, r.New)).ToHashSet();
                function.IsChanged = found.Contains(Same.No);
                function.IsUnsure = !function.IsChanged && found.Contains(Same.NotKnown);
            }
        }

        private void Pair(Function old, Function @new)
        {
            // When it calls several functions with the same code, only their order tells them apart, and that can have changed.
            var alike = old.Addresses.Distinct().Where(_oldAt.ContainsKey).GroupBy(a => (_oldAt[a].Name, _oldAt[a].Code)).Where(g => g.Skip(1).Any()).SelectMany(g => g).ToHashSet();
            // A function counts once for each address, however often it uses it. A number that stays the same is most likely no address.
            foreach (var (before, after) in old.Pair(@new).Where(r => r.Old.Kind != ReferenceKind.Number || r.Old.Value != r.New.Value).Select(r => (r.Old.Value, r.New.Value)).Distinct())
            {
                _oldUses.Add(before, after, alike.Contains(before) ? null : old);
                _newUses.Add(after, before, null);
            }
        }

        /// <summary>Whether several functions lead from one address to the other one, and none leads elsewhere. A single one can have changed what it uses.</summary>
        private bool IsProven(ulong old, ulong @new) => _oldUses.Count(old, @new) >= 2 && _oldUses.Only(old) == @new && _newUses.Only(@new) == old;

        /// <summary>
        /// Pairs functions with the same code. They are the same when two paired functions call both at the same place, or when
        /// both call the same function and no other one does. For the last one that is left, one caller is enough, and a text
        /// that no other one has when there never was another function with this code. What several functions use shows nothing:
        /// a function that came for one that is gone can use it too. Only when everything in the code is known does the last one
        /// need no such support, because then it does the same, whichever function it is.
        /// </summary>
        private void TellApart(Group group)
        {
            var (old, @new) = (group.Old, group.New);
            foreach (var function in old.ToList())
            {
                if (function.Address is not { } address || _oldUses.Only(address) is not { } now || IsOther(function, _newAt.GetValueOrDefault(now)) is not { } other || CallersOf(function, other) < 2)
                    continue;
                if (IsPossible(function, other))
                {
                    Pair(function, other);
                    continue;
                }
                old.Remove(function);
                @new.Remove(other);
            }
            RemovePairs();
            // First all, and then the pairs, so that no pair changes what the others are compared with.
            foreach (var (function, other) in old.Select(f => (f, Other: IsOther(f, OnlyCallerOfTheSame(f)))).ToList())
            {
                if (other is { Other: null } && IsPossible(function, other))
                    Pair(function, other);
            }
            RemovePairs();
            if (old is [var last] && @new is [var lastLater] && IsPossible(last, lastLater) && (CallersOf(last, lastLater) > 0 || group.IsSingle && HasTextOfItsOwn(last) || DoesTheSame(last, lastLater, group.IsSingle)))
            {
                Pair(last, lastLater);
                RemovePairs();
            }

            void RemovePairs()
            {
                old.RemoveAll(f => f.Other is not null);
                @new.RemoveAll(f => f.Other is not null);
            }

            static Function? IsOther(Function function, Function? other) => other is { Other: null } && other.Name == function.Name && other.Code == function.Code ? other : null;
        }

        /// <summary>Whether nothing in the code that is certain is another one in the later function.</summary>
        private bool IsPossible(Function old, Function @new) => old.Addresses.Zip(@new.Addresses).All(a => LeadsTo(a.First) is not { } known || known == a.Second);

        /// <summary>
        /// Whether the whole code is there and each address in it is known to be the same. Only functions that are paired already
        /// can show that, so two functions never support each other. Without any address, no other function may have this code.
        /// </summary>
        private bool DoesTheSame(Function old, Function @new, bool isSingle)
        {
            if (!old.IsWhole || !@new.IsWhole)
                return false;
            var others = old.Addresses.Zip(@new.Addresses).Where(a => !IsInItself(a.First, a.Second)).ToList();
            return others.Count == 0 ? isSingle : others.TrueForAll(a => LeadsTo(a.First) == a.Second);

            // The function itself, or a label in it.
            bool IsInItself(ulong before, ulong after) =>
                old.Address is { } start && @new.Address is { } now && before - start == after - now && (before == start || Before(_oldStarts, before) == start && Before(_newStarts, after) == now);
        }

        /// <summary>The number of paired functions that call both at the same place, up to two; 0 when another one calls them at different places.</summary>
        private int CallersOf(Function old, Function @new) => old.Address is { } address && @new.Address is { } now && !IsContradicted(old, @new) ? _oldUses.By(address, now).Count() : 0;

        /// <summary>The later function that alone calls what this one alone calls.</summary>
        private Function? OnlyCallerOfTheSame(Function function) =>
            function.Addresses.Where(a => a != function.Address && _oldAt.TryGetValue(a, out var called) && called.Other is not null && OnlyUserOf(called, _oldUsers) == function)
                .Select(a => OnlyUserOf(_oldAt[a].Other!, _newUsers)).FirstOrDefault(f => f is not null);

        /// <summary>The only function that uses this one; null when there are several or none. The engine also names callers that are not in the evidence.</summary>
        private static Function? OnlyUserOf(Function called, Dictionary<ulong, Function?> users) =>
            users.GetValueOrDefault(called.Address!.Value) is { } user && called.Head.HeadCallers.All(c => c == user.Head.Function || c == called.Head.Function) ? user : null;

        private bool HasTextOfItsOwn(Function function) => function.Texts.Any(t => _oldTexts[t] is not null && _newTexts.GetValueOrDefault(t) is not null);

        /// <summary>For each thing that functions use, the only one that uses it; null when there are several.</summary>
        private static Dictionary<T, Function?> UsersOf<T>(IEnumerable<Function> functions, Func<Function, IEnumerable<T>> used) where T : notnull
        {
            var users = new Dictionary<T, Function?>();
            foreach (var function in functions)
            {
                foreach (var one in used(function).Distinct())
                    users[one] = users.ContainsKey(one) ? null : function;
            }
            return users;
        }

        /// <summary>Functions with the same code of which nobody knows yet which one is which.</summary>
        private sealed class Group(List<Function> old, List<Function> @new)
        {
            public List<Function> Old { get; } = old;
            public List<Function> New { get; } = @new;

            /// <summary>No other function had or has this code.</summary>
            public bool IsSingle { get; } = old.Count == 1 && @new.Count == 1;
        }

        /// <summary>Whether another function shows that one of them is not the other one.</summary>
        private bool IsContradicted(Function old, Function @new) =>
            old.Address is { } address && @new.Address is { } now && (_oldUses.Has(address) || _newUses.Has(now)) && (_oldUses.Only(address) != now || _newUses.Only(now) != address);

        /// <summary>What is at the address in the later build; null when that is not certain.</summary>
        private ulong? LeadsTo(ulong old) => _oldAt.TryGetValue(old, out var function) ? function.Other?.Address : _oldUses.Only(old) is { } now && IsProven(old, now) ? now : null;

        /// <summary>
        /// Nobody can tell which of these functions is which, but each address and number in an earlier one has to be at the same
        /// place in one of the later ones.
        /// </summary>
        private void FindChangesIn(List<Function> old, List<Function> @new)
        {
            var later = new List<HashSet<ulong>>();
            foreach (var function in @new)
            {
                var place = 0;
                foreach (var address in function.Addresses)
                {
                    if (place == later.Count)
                        later.Add([]);
                    later[place++].Add(address);
                }
            }
            foreach (var function in old)
                function.IsChanged = function.References.Where((r, place) => !IsThere(r, later[place])).Any();

            bool IsThere(Reference reference, HashSet<ulong> addresses) =>
                LeadsTo(reference.Value) is { } now ? addresses.Contains(now)
                : _oldAt.ContainsKey(reference.Value) || reference.Kind != ReferenceKind.Number || addresses.Contains(reference.Value);
        }

        /// <summary>Whether both are at the same distance from the begin of the same function, and not the last one, because data comes behind it.</summary>
        private bool IsInSameFunction(ulong old, ulong @new)
        {
            var (before, after) = (Before(_oldStarts, old), Before(_newStarts, @new));
            return before is { } start && after is { } now && _oldAt[start].Other == _newAt[now] && old - start == @new - now;
        }

        /// <summary>The start of the function that an address is in; null for the last function, because data comes behind it.</summary>
        private static ulong? Before(ulong[] starts, ulong address)
        {
            var place = Array.BinarySearch(starts, address);
            place = place < 0 ? ~place - 1 : place;
            return place >= 0 && place < starts.Length - 1 ? starts[place] : null;
        }

        private Same Compare(Reference old, Reference @new)
        {
            var (before, after) = (_oldAt.GetValueOrDefault(old.Value), _newAt.GetValueOrDefault(@new.Value));
            var isNumber = old.Kind == ReferenceKind.Number;
            if (before?.Other is not null || after?.Other is not null)
                return before?.Other == after ? Same.Yes : Same.No;
            if (before is not null && after is not null)
            {
                if (before.Twins != after.Twins || before.Name != after.Name || before.Twins is not null && !IsPossible(before, after))
                    return Same.No;
                // One with a real name that changed.
                if (!before.IsUnnamed && before.Twins is null)
                    return Same.Yes;
            }
            var isUsed = _oldUses.Has(old.Value) || _newUses.Has(@new.Value);
            if (before is null && after is null)
            {
                if (!isUsed)
                    return isNumber && old.Value == @new.Value ? Same.Yes : Same.NotKnown;
                if (isNumber && IsInSameFunction(old.Value, @new.Value))
                    return Same.Yes;
                if (_oldUses.Most(old.Value) != @new.Value || _newUses.Most(@new.Value) != old.Value)
                    return Same.No;
                if (old.Kind == ReferenceKind.Data || _oldUses.Count(old.Value, @new.Value) >= 2)
                    return Same.Yes;
                // A number that only this function has can be a color or a limit.
                return isNumber && old.Value != @new.Value ? Same.No : isNumber ? Same.Yes : Same.NotKnown;
            }
            if (IsProven(old.Value, @new.Value) && _oldUses.By(old.Value, @new.Value).Count() == 2)
                return Same.Yes;
            return isNumber && (before is null || after is null) || isUsed && (_oldUses.Only(old.Value) != @new.Value || _newUses.Only(@new.Value) != old.Value) ? Same.No : Same.NotKnown;
        }

        // ── Quotes ───────────────────────────────────────────────────────────

        /// <summary>
        /// Looks for the quote of a fact: in the same function, and when that has no name and changed, in all others that are
        /// not known to be another one. Then the quote has to be in one place of both builds, and each address in it known.
        /// </summary>
        /// <returns>The fact with its new place, quote and subject; null when it is not certain.</returns>
        public SpecFact? FindAgain(SpecFact fact, string[] quote)
        {
            if (OldFile(fact.File) is not { } function || function.LineOf(quote, fact.Line) is not { } line)
                return null;
            var count = quote.Length;
            // Its lines are still there, but perhaps in another function.
            if (function.Twins is not null)
                return null;
            if (function.Other is { } same)
                return Take(same, NthOf(function, same));
            if (!function.IsUnnamed)
            {
                var named = New.Where(f => !f.IsUnnamed && f.Head.Function == function.Head.Function).ToList();
                // Of several functions with this name, the one with the same parameters counts, as far as that is known.
                if (named.FindAll(f => f.Name == function.Name) is { Count: > 0 } sameParameters)
                    named = sameParameters;
                return named.FindAll(f => f.PlacesOf(function, line, count).Any()) is [var only] ? Take(only, NthOf(function, only)) : null;
            }
            var before = Old.Where(f => f.Other is null).SelectMany(f => f.PlacesOf(function, line, count)).Take(2).Count();
            var after = New.SelectMany(f => f.PlacesOf(function, line, count).Select(l => (Function: f, Line: l))).Take(2).ToList();
            return before == 1 && after is [var place] && place.Function.Other is null ? Take(place.Function, place.Line) : null;

            // The same one of several equal places; when there are more or less of them now, the nearest one.
            int? NthOf(Function old, Function @new)
            {
                var (places, now) = (old.PlacesOf(old, line, count).ToList(), @new.PlacesOf(old, line, count).ToList());
                return now.Count == 0 ? null : places.Count == now.Count ? now[places.IndexOf(line)] : now.MinBy(l => Math.Abs((long)l - line));
            }

            SpecFact? Take(Function found, int? at)
            {
                if (at is not { } place)
                    return null;
                var known = function.ReferencesIn(line, count).Zip(found.ReferencesIn(place, count), Compare);
                return known.All(s => s == Same.Yes) && found.QuoteOf(place, count) is { } text
                    ? fact with { File = found.Head.Evidence.File, Line = place, Quote = text, Subject = found.Head.Function, Sha256 = found.Head.Evidence.BinarySha256 }
                    : null;
            }
        }
    }

    /// <summary>For each address of one build, the addresses that the other build has at the same places, with the number of functions.</summary>
    private sealed class Uses
    {
        private readonly Dictionary<ulong, Dictionary<ulong, (int Count, Function? First, Function? Second)>> _all = [];

        /// <param name="address">The address in this build.</param>
        /// <param name="other">The one at the same place in the other build.</param>
        /// <param name="by">The function that shows it; null when it is only counted.</param>
        public void Add(ulong address, ulong other, Function? by)
        {
            if (!_all.TryGetValue(address, out var others))
                _all[address] = others = new Dictionary<ulong, (int, Function?, Function?)>(1);
            var use = others.GetValueOrDefault(other);
            others[other] = use.First is null ? (use.Count + 1, by, null) : (use.Count + 1, use.First, use.Second ?? by);
        }

        public int Count(ulong address, ulong other) => _all.TryGetValue(address, out var others) ? others.GetValueOrDefault(other).Count : 0;

        /// <summary>Two of the functions that show it, or all when there are less.</summary>
        public IEnumerable<Function> By(ulong address, ulong other) =>
            _all.TryGetValue(address, out var others) && others.TryGetValue(other, out var use) ? new[] { use.First, use.Second }.OfType<Function>() : [];

        public bool Has(ulong address) => _all.ContainsKey(address);

        /// <summary>The address at all of its places; null when there are several or none.</summary>
        public ulong? Only(ulong address) => _all.TryGetValue(address, out var others) && others.Count == 1 ? others.Keys.First() : null;

        /// <summary>The address at more of its places than any other one; null when there is none.</summary>
        public ulong? Most(ulong address)
        {
            if (!_all.TryGetValue(address, out var others))
                return null;
            var most = others.Values.Max(o => o.Count);
            return others.Where(o => o.Value.Count == most).Take(2).ToList() is [var one] ? one.Key : null;
        }
    }

    // ── Both builds ──────────────────────────────────────────────────────────

    private readonly Dictionary<string, Part> _parts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, AddressRange> _newRanges;

    /// <param name="earlier">The index of the earlier copies; empty when it cannot be used.</param>
    /// <param name="texts">The text of these copies. Those that were changed are missing.</param>
    /// <param name="now">The new index.</param>
    /// <param name="nowTexts">The text of the new copies.</param>
    public NativeBuilds(IReadOnlyList<EvidenceFile> earlier, IReadOnlyDictionary<string, string> texts, IReadOnlyList<EvidenceFile> now, IReadOnlyDictionary<string, string> nowTexts)
    {
        (Earlier, Now) = (Copies(earlier, texts), Copies(now, nowTexts));
        var (before, after) = (CodeChanges.Programs(earlier), CodeChanges.Programs(now));
        // Of the same program file, only the way in which the engine writes it can differ.
        bool IsOfOther(EvidenceFile file, HashSet<string> programs) => PseudocodeFile.IsOne(file.File) && !programs.Contains(file.BinarySha256);
        bool IsWithPseudocode(string program) => earlier.Any(f => PseudocodeFile.IsOne(f.File) && f.BinarySha256.Equals(program, StringComparison.OrdinalIgnoreCase));
        _newRanges = RangesOf(Now);
        IsMissing = earlier.Any(f => (IsOfOther(f, after) || HasRange(f.File) && !after.Contains(f.BinarySha256) && IsWithPseudocode(f.BinarySha256)) && !texts.ContainsKey(f.File));
        var (oldCopies, newCopies) = (Earlier.Where(c => IsOfOther(c.File, after)).ToList(), Now.Where(c => IsOfOther(c.File, before)).ToList());
        if (oldCopies.Count == 0)
            return;
        // An earlier Prybar did not copy the start function, so nothing can be said about it, and it must not change what is said about others.
        var known = oldCopies.Select(c => PseudocodeFile.Parse(c.File, c.Text)).SelectMany(f => (string[])[.. f.IsStart ? [FolderOf(f.Evidence.File)] : (string[])[], FolderOf(f.Evidence.File) + f.Function]).ToHashSet(StringComparer.Ordinal);
        newCopies.RemoveAll(c => PseudocodeFile.Parse(c.File, c.Text) is { IsStart: true } start && !known.Contains(FolderOf(c.File.File)) && !known.Contains(FolderOf(c.File.File) + start.Function));
        // A range that is known for one build only counts for the other one too. Without one, an address is compared as a
        // number, and then a quote can be found in another function, which has this number now.
        var (oldRanges, newRanges) = (RangesOf(Earlier), new Dictionary<string, AddressRange>(_newRanges, StringComparer.OrdinalIgnoreCase));
        var programs = oldCopies.ToLookup(c => FolderOf(c.File.File), c => c.File.BinarySha256, StringComparer.Ordinal);
        foreach (var (folder, hash) in newCopies.Select(c => (FolderOf(c.File.File), c.File.BinarySha256)).Distinct())
        {
            foreach (var oldHash in programs[folder].Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (newRanges.TryGetValue(hash, out var range))
                    oldRanges.TryAdd(oldHash, range);
                else if (oldRanges.TryGetValue(oldHash, out range))
                    newRanges[hash] = range;
            }
        }
        // An earlier Prybar did not write the short texts. Then they are new in all functions, and say nothing about a change.
        var withShortTexts = FoldersWithShortTexts(Earlier, oldCopies);
        withShortTexts.IntersectWith(FoldersWithShortTexts(Now, newCopies));
        var old = ByFolder(oldCopies, oldRanges, withShortTexts);
        var later = ByFolder(newCopies, newRanges, withShortTexts);
        foreach (var folder in old.Keys.Union(later.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            var (one, other) = (old.GetValueOrDefault(folder) ?? [], later.GetValueOrDefault(folder) ?? []);
            _parts[folder] = new Part(folder, one, other, one.Count > 0 && other.Count > 0 && one[0].Head.Engine != other[0].Head.Engine);
        }
    }

    /// <summary>All earlier copies of which the text is known.</summary>
    public IReadOnlyList<(EvidenceFile File, string Text)> Earlier { get; }
    public IReadOnlyList<(EvidenceFile File, string Text)> Now { get; }

    private static List<(EvidenceFile File, string Text)> Copies(IReadOnlyList<EvidenceFile> files, IReadOnlyDictionary<string, string> texts) =>
        [.. files.Where(f => texts.ContainsKey(f.File)).Select(f => (f, texts[f.File]))];

    /// <summary>An earlier copy of another program file is missing or was changed.</summary>
    public bool IsMissing { get; }

    /// <summary>The programs and libraries of which the file is another one now; empty when there is no earlier pseudocode of such a one.</summary>
    public IEnumerable<Part> Parts => _parts.Values;

    /// <summary>The program or library of a copy, when its functions could be compared.</summary>
    public Part? PartWith(string file) => _parts.GetValueOrDefault(FolderOf(file)) is { IsOtherEngine: false } part && part.OldFile(file) is not null ? part : null;

    /// <summary>
    /// Of several places that say the same in functions without a name, the one in the function that an earlier fact was found
    /// in. When nobody can tell which one that is, one that can be it comes before one that is known to be another function.
    /// </summary>
    public SpecFact Follow(SpecFact fact, IReadOnlyList<SpecFact> places)
    {
        if (PartWith(fact.File) is not { } part)
            return places.FirstOrDefault(p => p.File == fact.File) ?? places[0];
        var before = part.OldFile(fact.File)!;
        var files = (before.Other is { } same ? [same] : part.New.Where(f => before.Twins is null ? f.Other is null : f.Twins == before.Twins)).Select(f => f.Head.Evidence.File).ToHashSet(StringComparer.Ordinal);
        return places.FirstOrDefault(p => files.Contains(p.File)) ?? places[0];
    }

    /// <summary>The function that an earlier fact was found in, when it has no name, did not change as far as is known, and is not known to be the one that the fact is in now; else null.</summary>
    public Function? LostTrackOf(SpecFact before, SpecFact now) =>
        PseudocodeFacts.IsUnnamed(before.Subject) && PartWith(before.File)?.OldFile(before.File) is { IsChanged: false } function && function.Other?.Head.Evidence.File != now.File ? function : null;

    /// <summary>Whether something in the quote can be an address of the new build. What lies there does not have to be what lay there before.</summary>
    public bool HoldsAddress(EvidenceFile file, string quote) =>
        PiecesOf(PseudocodeFile.Parse(file, quote), _newRanges.TryGetValue(file.BinarySha256, out var range) ? range : null, hasShortTexts: false).Any(p => p.References.Count > 0);

    internal static string FolderOf(string file) => file[..(file.LastIndexOf('/') + 1)];

    private static Dictionary<string, List<Function>> ByFolder(IEnumerable<(EvidenceFile File, string Text)> copies, Dictionary<string, AddressRange> ranges, HashSet<string> withShortTexts) =>
        copies.GroupBy(c => FolderOf(c.File.File), StringComparer.Ordinal).ToDictionary(g => g.Key,
            g => g.Select(c => new Function(PseudocodeFile.Parse(c.File, c.Text), ranges.TryGetValue(c.File.BinarySha256, out var range) ? range : null, withShortTexts.Contains(g.Key))).ToList(), StringComparer.Ordinal);

    internal static bool HasRange(string file) => file == EvidenceCopies.ProgramFile || file.StartsWith(EvidenceCopies.LibrariesCopies, StringComparison.Ordinal);

    private static HashSet<string> FoldersWithShortTexts(IEnumerable<(EvidenceFile File, string Text)> all, IEnumerable<(EvidenceFile File, string Text)> copies)
    {
        var programs = all.Where(c => HasRange(c.File.File) && ShortTextsLine().IsMatch(c.Text)).Select(c => c.File.BinarySha256).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return copies.Where(c => programs.Contains(c.File.BinarySha256)).Select(c => FolderOf(c.File.File)).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>The addresses of each program and library, by its hash. Without its file they are not known.</summary>
    internal static Dictionary<string, AddressRange> RangesOf(IEnumerable<(EvidenceFile File, string Text)> copies)
    {
        var ranges = new Dictionary<string, AddressRange>(StringComparer.OrdinalIgnoreCase);
        foreach (var (file, text) in copies.Where(c => HasRange(c.File.File)))
        {
            if (RangeLine().Match(text) is { Success: true } line && NumberOf(line.Groups["first"].Value) is { } first && NumberOf(line.Groups["end"].Value) is { } end)
                ranges.TryAdd(file.BinarySha256, new AddressRange(first, end));
        }
        return ranges;
    }

    // ── Code without addresses ───────────────────────────────────────────────

    private static ulong? NumberOf(string? text) =>
        text is not null && text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && ulong.TryParse(text.AsSpan(2).TrimEnd("uUlL"), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var number) ? number : null;

    private static IEnumerable<Piece> PiecesOf(PseudocodeFile file, AddressRange? range, bool hasShortTexts)
    {
        var tokens = file.Tokens;
        // For each open bracket, whether what is in it becomes a pointer.
        var brackets = new Stack<bool>();
        for (var at = 0; at < tokens.Count; at++)
        {
            var token = tokens[at];
            if (Is(at, "(") || Is(at, "["))
                brackets.Push(Is(at, "(") && (IsAfterPointerCast(at) || Is(at - 1, "(") && brackets.TryPeek(out var isOuter) && isOuter));
            else if (Is(at, ")") || Is(at, "]"))
                brackets.TryPop(out _);
            var text = token.Kind is PseudoTokenKind.Word or PseudoTokenKind.Number ? file.TextAt(token.Text)
                : PseudocodeFile.IsLiteral(token) && file.CutAt(token) is { } address ? file.TextAt(address) : null;
            if (text is null && hasShortTexts && token.Kind == PseudoTokenKind.Word)
                text = file.ShortTexts.GetValueOrDefault(token.Text);
            // The sign before it keeps it apart from a text that stands in the code itself.
            if (text is not null)
                yield return new Piece(token.Line, "\u0001" + text, []);
            else if (token.Kind == PseudoTokenKind.Number && NumberOf(token.Text) is { } number && range?.Holds(number) == true)
                yield return new Piece(token.Line, "0x", [new Reference(number, IsUsedAsAddress(at) ? ReferenceKind.Data : ReferenceKind.Number)]);
            else if (token.Kind == PseudoTokenKind.Word)
                yield return WithoutAddresses(token, range);
            else
                yield return new Piece(token.Line, token.Text, []);
        }

        bool Is(int at, string sign) => at >= 0 && at < tokens.Count && tokens[at].Kind == PseudoTokenKind.Sign && tokens[at].Text == sign;

        // Only a type can end with this sign.
        bool IsAfterPointerCast(int at) => Is(at - 1, ")") && Is(at - 2, "*");

        // "*(int *)0x403000", "(char *)0x403000" and "*(int *)(n * 4 + 0x403000)", but not a factor or an argument.
        bool IsUsedAsAddress(int at) => IsAfterPointerCast(at)
            || brackets.TryPeek(out var isPointer) && isPointer && (Is(at - 1, "(") || Is(at - 1, "+")) && (Is(at + 1, ")") || Is(at + 1, "+") || Is(at + 1, "-"));
    }

    private static Piece WithoutAddresses(PseudoToken word, AddressRange? range)
    {
        var name = word.Text;
        // A hidden line, or a variable whose name ends with its place on the stack.
        if (name[0] == '[' || PseudocodeFacts.IsOnStack(name))
            return new Piece(word.Line, name, []);
        List<Reference>? found = null;
        var text = AddressInName().Replace(name, match =>
        {
            if (!IsAddress(match, name, range, out var address))
                return match.Value;
            (found ??= []).Add(new Reference(address, name[..match.Index] is var word && (word.EndsWith("FUN_", StringComparison.Ordinal) || word.EndsWith("sub_", StringComparison.Ordinal)) ? ReferenceKind.Function : ReferenceKind.Data));
            return "";
        });
        return new Piece(word.Line, text, found ?? []);
    }

    /// <summary>Ghidra writes at least 8 digits. With fewer, or when the addresses of the program are not known, the word before them has to be one of the engine.</summary>
    private static bool IsAddress(Match match, string name, AddressRange? range, out ulong address) =>
        ulong.TryParse(match.ValueSpan, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out address) && (range is { } known
            ? known.Holds(address) && (match.Length >= 8 || EngineWord().IsMatch(name[..match.Index]))
            : match.Length >= 6 && match.ValueSpan.ContainsAnyInRange('0', '9') && EngineWord().IsMatch(name[..match.Index]));

    [GeneratedRegex(@"\\.", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex Escape();

    [GeneratedRegex("(?<=[_@]|Ram|r0x)[0-9A-Fa-f]{5,16}(?![0-9A-Za-z])", RegexOptions.CultureInvariant)]
    private static partial Regex AddressInName();

    /// <summary>What Ghidra and zword write before an address, at the end of the part of a name before it.</summary>
    [GeneratedRegex(@"(?:(?:^|::)_{0,2}(?:thunk_)*(?:PTR_)*(?:FUN|sub|DAT|UNK|LAB|L|PTR|g|s|u|switchD|switchdataD|caseD|exception_continuation|unknown_\w+)_|(?:Catch|Catch_All|Unwind)@|Ram|r0x)\z", RegexOptions.CultureInvariant)]
    private static partial Regex EngineWord();

    [GeneratedRegex(@"^address range: (?<first>0x[0-9A-Fa-f]+) to (?<end>0x[0-9A-Fa-f]+)", RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex RangeLine();

    [GeneratedRegex($"^{MetadataFacts.Pseudocode}: .*{PseudocodeCopies.WithShortTexts}\r?$", RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex ShortTextsLine();
}
