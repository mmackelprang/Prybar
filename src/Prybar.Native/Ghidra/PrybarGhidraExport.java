// Prybar Ghidra headless post-script.
//
// Exports the analyzed program as JSON so Prybar can attach functions, call graphs, strings and
// (optionally) decompiled pseudocode to its knowledge base. Run through analyzeHeadless:
//
//   analyzeHeadless <projDir> <projName> -import <binary> -deleteProject \
//       -scriptPath <dir containing this file> \
//       -postScript PrybarGhidraExport.java <output.json> [decompile:true|false] [maxFunctions:N] [maxPseudocodeChars:N]
//
// The options use a colon because analyzeHeadless.bat splits its arguments at an equals sign.
//
// The script never modifies the input file. In Ghidra's own ephemeral project it adds what the analysis left out:
// functions whose address is only handed over, and the values of calls that hand over a text with places for them.
//
// @category Prybar

import java.io.FileWriter;
import java.io.IOException;
import java.io.Writer;
import java.util.ArrayDeque;
import java.util.ArrayList;
import java.util.Collection;
import java.util.Comparator;
import java.util.Deque;
import java.util.HashSet;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Set;
import java.util.StringJoiner;
import java.util.TreeMap;
import java.util.TreeSet;
import java.util.regex.Matcher;
import java.util.regex.Pattern;

import ghidra.app.cmd.disassemble.DisassembleCommand;
import ghidra.app.decompiler.DecompInterface;
import ghidra.app.decompiler.DecompileOptions;
import ghidra.app.decompiler.DecompileResults;
import ghidra.app.script.GhidraScript;
import ghidra.app.util.PseudoDisassembler;
import ghidra.framework.options.Options;
import ghidra.program.database.function.OverlappingFunctionException;
import ghidra.program.model.address.Address;
import ghidra.program.model.address.AddressOutOfBoundsException;
import ghidra.program.model.address.AddressRange;
import ghidra.program.model.address.AddressSet;
import ghidra.program.model.address.AddressSetView;
import ghidra.program.model.data.CharDataType;
import ghidra.program.model.data.DataType;
import ghidra.program.model.data.DoubleDataType;
import ghidra.program.model.data.FunctionDefinitionDataType;
import ghidra.program.model.data.IntegerDataType;
import ghidra.program.model.data.LongLongDataType;
import ghidra.program.model.data.ParameterDefinition;
import ghidra.program.model.data.ParameterDefinitionImpl;
import ghidra.program.model.data.PointerDataType;
import ghidra.program.model.data.StringDataInstance;
import ghidra.program.model.data.StructureDataType;
import ghidra.program.model.data.Undefined;
import ghidra.program.model.data.UnsignedIntegerDataType;
import ghidra.program.model.data.UnsignedLongLongDataType;
import ghidra.program.model.data.VoidDataType;
import ghidra.program.model.data.WideCharDataType;
import ghidra.program.model.lang.OperandType;
import ghidra.program.model.lang.Register;
import ghidra.program.model.listing.Bookmark;
import ghidra.program.model.listing.Data;
import ghidra.program.model.listing.DataIterator;
import ghidra.program.model.listing.Function;
import ghidra.program.model.listing.FunctionIterator;
import ghidra.program.model.listing.FunctionManager;
import ghidra.program.model.listing.Instruction;
import ghidra.program.model.listing.Listing;
import ghidra.program.model.listing.Program;
import ghidra.program.model.mem.Memory;
import ghidra.program.model.mem.MemoryAccessException;
import ghidra.program.model.mem.MemoryBlock;
import ghidra.program.model.pcode.FunctionPrototype;
import ghidra.program.model.pcode.HighFunctionDBUtil;
import ghidra.program.model.pcode.PcodeOp;
import ghidra.program.model.pcode.Varnode;
import ghidra.program.model.reloc.RelocationTable;
import ghidra.program.model.scalar.Scalar;
import ghidra.program.model.sourcemap.SourceMapEntry;
import ghidra.program.model.symbol.Reference;
import ghidra.program.model.symbol.ReferenceIterator;
import ghidra.program.model.symbol.SourceType;
import ghidra.program.model.symbol.StackReference;
import ghidra.program.model.symbol.Symbol;
import ghidra.program.model.symbol.SymbolIterator;
import ghidra.program.model.symbol.SymbolType;
import ghidra.util.exception.CancelledException;
import ghidra.util.exception.InvalidInputException;

public class PrybarGhidraExport extends GhidraScript {

    public static final String SCRIPT_VERSION = "8";

    // The same marks as in FunctionOrigin.cs, where a test compares them.
    private static final String[] LIBRARY_FOLDERS = {
        "/vc/include/", "/vc/tools/msvc/", "/crt_bld/", "/vc/crt/src/", "/vc98/crt/src/", "/vctools/crt", "/crts/ucrt/",
        "/windows kits/", "/microsoft sdks/", "/public/sdk/inc/",
        "/vc/atlmfc/", "/vc98/atl/", "/vc98/mfc/", "/vc98/include/"
    };
    private static final String[] LIBRARY_NAMES = { "std::", "_RTC_" };

    /** The functions that this script made because their address is handed over, each with the functions that do that. */
    private final Map<Address, Set<Function>> handedOver = new TreeMap<>();

    /** Where the functions begin that were there without this script. */
    private final Set<Address> known = new HashSet<>();

    /** A function with what decides its place in the output. */
    private record Candidate(Function function, Set<String> sourcePaths, boolean functionId, boolean isAdded) {
        /**
         * The program's own code, code of unknown origin, library code, stubs that only jump to another function. Those that
         * are only there through this script come last, so that the limit never takes one of the others away for them.
         */
        int place() {
            if (isAdded) return 4;
            if (function.isThunk()) return 3;
            for (String path : sourcePaths) {
                if (!isInLibraryFolder(path)) return 0;
            }
            if (!sourcePaths.isEmpty() || functionId) return 2;
            String name = function.getName(true);
            for (String start : LIBRARY_NAMES) {
                if (name.startsWith(start)) return 2;
            }
            return 1;
        }

        private static boolean isInLibraryFolder(String sourcePath) {
            String path = sourcePath.replace('\\', '/').toLowerCase(Locale.ROOT);
            for (String folder : LIBRARY_FOLDERS) {
                if (path.contains(folder)) return true;
            }
            return false;
        }
    }

    @Override
    protected void run() throws Exception {
        String[] args = getScriptArgs();
        if (args.length < 1) {
            printerr("PrybarGhidraExport: output path argument is required");
            return;
        }
        String outputPath = args[0];
        boolean decompile = false;
        int maxFunctions = 2000;
        int maxPseudocodeChars = 20000;
        for (int i = 1; i < args.length; i++) {
            String a = args[i];
            if (a.startsWith("decompile:")) {
                decompile = Boolean.parseBoolean(a.substring("decompile:".length()));
            } else if (a.startsWith("maxFunctions:")) {
                maxFunctions = Integer.parseInt(a.substring("maxFunctions:".length()));
            } else if (a.startsWith("maxPseudocodeChars:")) {
                maxPseudocodeChars = Integer.parseInt(a.substring("maxPseudocodeChars:".length()));
            }
        }

        addFunctionsHandedOver();
        // The other calls stay as Ghidra wrote them. A cancellation is a checked exception.
        try {
            if (decompile) new CallValues().add();
        } catch (RuntimeException e) {
            printerr("PrybarGhidraExport: values of formatted texts can be missing: " + e);
        }

        DecompInterface decomp = null;
        if (decompile) {
            decomp = new DecompInterface();
            decomp.setOptions(new DecompileOptions());
            decomp.toggleCCode(true);
            decomp.toggleSyntaxTree(false);
            if (!decomp.openProgram(currentProgram)) {
                printerr("PrybarGhidraExport: decompiler failed to open program: " + decomp.getLastMessage());
                decomp = null;
            }
        }

        try (Writer w = new FileWriter(outputPath, java.nio.charset.StandardCharsets.UTF_8)) {
            w.write("{");
            w.write("\"scriptVersion\":\"" + SCRIPT_VERSION + "\",");
            w.write("\"program\":{");
            w.write("\"name\":" + q(currentProgram.getName()) + ",");
            w.write("\"executableFormat\":" + q(currentProgram.getExecutableFormat()) + ",");
            w.write("\"languageId\":" + q(currentProgram.getLanguageID().getIdAsString()) + ",");
            w.write("\"compilerSpecId\":" + q(currentProgram.getCompilerSpec().getCompilerSpecID().getIdAsString()) + ",");
            w.write("\"imageBase\":" + q("0x" + currentProgram.getImageBase().toString(false)) + ",");
            w.write("\"sha256\":" + q(nullToEmpty(currentProgram.getExecutableSHA256())) + ",");
            w.write("\"pdbLoaded\":" + isPdbLoaded());
            w.write("},");

            writeMemoryBlocks(w);
            w.write(",");
            writeStrings(w);
            w.write(",");
            writeExternalSymbols(w);
            w.write(",");
            writeFunctions(w, decomp, maxFunctions, maxPseudocodeChars);
            w.write("}");
        } finally {
            if (decomp != null) {
                decomp.dispose();
            }
        }
        println("PrybarGhidraExport: wrote " + outputPath);
    }

    private void writeMemoryBlocks(Writer w) throws IOException {
        w.write("\"memoryBlocks\":[");
        boolean first = true;
        for (MemoryBlock b : currentProgram.getMemory().getBlocks()) {
            if (!first) w.write(",");
            first = false;
            w.write("{\"name\":" + q(b.getName())
                + ",\"start\":" + q("0x" + b.getStart().toString(false))
                + ",\"size\":" + b.getSize()
                + ",\"read\":" + b.isRead()
                + ",\"write\":" + b.isWrite()
                + ",\"execute\":" + b.isExecute()
                + ",\"initialized\":" + b.isInitialized() + "}");
        }
        w.write("]");
    }

    private void writeStrings(Writer w) throws IOException {
        w.write("\"strings\":[");
        boolean first = true;
        DataIterator it = currentProgram.getListing().getDefinedData(true);
        int count = 0;
        while (it.hasNext() && !monitor.isCancelled() && count < 50000) {
            Data d = it.next();
            if (!d.hasStringValue()) continue;
            StringDataInstance sdi = StringDataInstance.getStringDataInstance(d);
            String value = sdi.getStringValue();
            if (value == null || value.isEmpty()) continue;
            if (!first) w.write(",");
            first = false;
            count++;
            w.write("{\"address\":" + q("0x" + d.getAddress().toString(false))
                + ",\"value\":" + q(value)
                + ",\"charset\":" + q(nullToEmpty(sdi.getCharsetName())) + "}");
        }
        w.write("]");
    }

    private void writeExternalSymbols(Writer w) throws IOException {
        w.write("\"externals\":[");
        boolean first = true;
        SymbolIterator it = currentProgram.getSymbolTable().getExternalSymbols();
        while (it.hasNext() && !monitor.isCancelled()) {
            Symbol s = it.next();
            if (!first) w.write(",");
            first = false;
            w.write("{\"name\":" + q(s.getName())
                + ",\"library\":" + q(s.getParentNamespace() == null ? "" : s.getParentNamespace().getName())
                + ",\"type\":" + q(s.getSymbolType() == SymbolType.FUNCTION ? "function" : "data") + "}");
        }
        w.write("]");
    }

    private void writeFunctions(Writer w, DecompInterface decomp, int maxFunctions, int maxPseudocodeChars) throws IOException {
        // The limit cuts from the end, so what says least about the program comes last.
        List<Candidate> ordered = new ArrayList<>();
        w.write("\"starts\":[");
        FunctionIterator it = currentProgram.getFunctionManager().getFunctions(true);
        boolean first = true;
        while (it.hasNext() && !monitor.isCancelled()) {
            Function f = it.next();
            if (!f.isExternal()) {
                if (!first) w.write(",");
                first = false;
                w.write(q("0x" + f.getEntryPoint().toString(false)));
            }
            ordered.add(new Candidate(f, sourcePaths(f), hasFunctionId(f), !f.isExternal() && !known.contains(f.getEntryPoint())));
        }
        w.write("],");
        // Functions with the same place stay in the order of their addresses.
        ordered.sort(Comparator.comparingInt(Candidate::place));

        w.write("\"functions\":[");
        first = true;
        int count = 0;
        int total = ordered.size();
        for (Candidate c : ordered) {
            if (count >= maxFunctions || monitor.isCancelled()) break;
            Function f = c.function();
            count++;
            if (!first) w.write(",");
            first = false;

            w.write("{\"name\":" + q(f.getName())
                + ",\"fullName\":" + q(f.getName(true))
                + ",\"nameSource\":" + q(nameSource(f))
                + ",\"sourcePaths\":" + list(c.sourcePaths())
                + ",\"functionId\":" + c.functionId()
                + ",\"entry\":" + q("0x" + f.getEntryPoint().toString(false))
                + ",\"size\":" + f.getBody().getNumAddresses()
                + ",\"isThunk\":" + f.isThunk()
                + ",\"isExternal\":" + f.isExternal()
                + ",\"signature\":" + q(f.getPrototypeString(false, false)));

            w.write(",\"callers\":");
            writeNameList(w, callersOf(f));
            if (c.isAdded()) {
                w.write(",\"handedOverBy\":");
                writeNameList(w, handedOver.getOrDefault(f.getEntryPoint(), Set.of()));
            }
            w.write(",\"callees\":");
            writeNameList(w, f.getCalledFunctions(monitor));

            w.write(",\"strings\":");
            writeReferencedStrings(w, f);

            if (decomp != null && !f.isExternal() && !f.isThunk()) {
                DecompileResults res = decomp.decompileFunction(f, 60, monitor);
                String code = res != null && res.decompileCompleted() && res.getDecompiledFunction() != null
                    ? res.getDecompiledFunction().getC() : null;
                if (code != null) {
                    if (code.length() > maxPseudocodeChars) {
                        // At the end of a line, because half a name could show a part of a path that is cut elsewhere.
                        int end = code.lastIndexOf('\n', maxPseudocodeChars);
                        if (end <= maxPseudocodeChars / 2) {
                            // The line is very long. No path in a name holds one of these characters.
                            end = maxPseudocodeChars;
                            while (end > 0 && !Character.isWhitespace(code.charAt(end - 1)) && "<>".indexOf(code.charAt(end - 1)) < 0) {
                                end--;
                            }
                        }
                        code = code.substring(0, end > 0 ? end : maxPseudocodeChars) + "\n/* ... truncated by Prybar (maxPseudocodeChars) ... */";
                    }
                    w.write(",\"pseudocode\":" + q(code));
                } else {
                    w.write(",\"pseudocode\":null,\"decompileError\":" + q(res == null ? "no result" : nullToEmpty(res.getErrorMessage())));
                }
            }
            w.write("}");
        }
        w.write("],");
        w.write("\"functionCount\":" + total + ",");
        w.write("\"functionsUndone\":" + undone + ",");
        writeWithoutFunction(w);
        w.write("\"functionsExported\":" + count + ",");
        w.write("\"truncated\":" + (total > count));
    }

    /** Where the shown name is from. A stub without a name of its own shows the name of the function it jumps to. */
    private static String nameSource(Function f) {
        Function named = f;
        if (f.isThunk() && f.getSymbol().getSource() == SourceType.DEFAULT) {
            Function target = f.getThunkedFunction(true);
            if (target != null) named = target;
        }
        return named.getSymbol().getSource().toString();
    }

    /**
     * The source files at the start of the function, as the debug file states them. An inlined header can be among them,
     * or the file of another function that the linker merged with this one.
     */
    private Set<String> sourcePaths(Function f) {
        Set<String> paths = new LinkedHashSet<>();
        try {
            for (SourceMapEntry e : currentProgram.getSourceFileManager().getSourceMapEntries(f.getEntryPoint())) {
                String path = e.getSourceFile().getPath();
                if (path != null && !path.isEmpty()) paths.add(path);
            }
        } catch (RuntimeException e) {
            // One damaged entry must not cost the whole export. A cancellation is a checked exception.
        }
        return paths;
    }

    /** Whether Ghidra recognized the code of a library function. */
    private boolean hasFunctionId(Function f) {
        try {
            for (Bookmark b : currentProgram.getBookmarkManager().getBookmarks(f.getEntryPoint())) {
                if (b.getCategory() != null && b.getCategory().contains("Function ID")) return true;
            }
        } catch (RuntimeException e) {
            // As above: the function then has no mark.
        }
        return false;
    }

    private boolean isPdbLoaded() {
        Options info = currentProgram.getOptions(Program.PROGRAM_INFO);
        return info.contains("PDB Loaded") && "true".equalsIgnoreCase(info.getValueAsString("PDB Loaded"));
    }

    private void writeNameList(Writer w, Set<Function> functions) throws IOException {
        List<String> names = new ArrayList<>();
        for (Function f : functions) names.add(f.getName());
        java.util.Collections.sort(names);
        w.write(list(names));
    }

    private static String list(Collection<String> texts) {
        StringJoiner joined = new StringJoiner(",", "[", "]");
        for (String text : texts) joined.add(q(text));
        return joined.toString();
    }

    private void writeReferencedStrings(Writer w, Function f) throws IOException {
        w.write("[");
        boolean first = true;
        Set<String> seen = new HashSet<>();
        ReferenceIterator refs = currentProgram.getReferenceManager().getReferenceIterator(f.getBody().getMinAddress());
        int budget = 20000;
        while (refs.hasNext() && budget-- > 0) {
            Reference r = refs.next();
            Address from = r.getFromAddress();
            if (!f.getBody().contains(from)) {
                if (from.compareTo(f.getBody().getMaxAddress()) > 0) break;
                continue;
            }
            Data d = currentProgram.getListing().getDataAt(r.getToAddress());
            if (d == null || !d.hasStringValue()) continue;
            String value = StringDataInstance.getStringDataInstance(d).getStringValue();
            if (value == null || value.isEmpty() || !seen.add(value)) continue;
            if (seen.size() > 64) break;
            if (!first) w.write(",");
            first = false;
            w.write(q(value));
        }
        w.write("]");
    }

    /** Also those that reach it through a stub that only jumps to it. */
    private Set<Function> callersOf(Function f) {
        Set<Function> callers = new LinkedHashSet<>(f.getCallingFunctions(monitor));
        Address[] stubs = f.getFunctionThunkAddresses(true);
        for (Address stub : stubs == null ? new Address[0] : stubs) {
            Function through = currentProgram.getFunctionManager().getFunctionAt(stub);
            if (through != null) callers.addAll(through.getCallingFunctions(monitor));
        }
        return callers;
    }

    // ── Functions that are only handed over ─────────────────────────────────────

    /** How often the functions are made again without those that changed others. */
    private static final int MAX_ROUNDS = 3;

    /** Places where a function would change one that Ghidra had found. */
    private final Set<Address> refused = new HashSet<>();
    private int undone;

    /** All places in the code whose address is handed over, each with the entries of the functions that do it. */
    private final Map<Address, Set<Address>> places = new TreeMap<>();

    /** Places whose bytes are no instructions of a compiler, or with which no function begins. */
    private final Set<Address> noCode = new HashSet<>();
    private CodeMap code;

    /**
     * Makes a function where the code stores the address of code, or hands it over, and Ghidra has none there. Functions
     * that are there already must keep their code. Ghidra also analyzes the new ones, and can then change others, so they are
     * compared afterwards, and what changed one of them is taken back.
     */
    private void addFunctionsHandedOver() throws CancelledException {
        Map<Address, AddressSetView> before = new TreeMap<>();
        for (Function f : currentProgram.getFunctionManager().getFunctions(true)) before.put(f.getEntryPoint(), new AddressSet(f.getBody()));
        known.addAll(before.keySet());
        code = CodeMap.of(currentProgram);
        // This keeps what is there now, so that only what comes later is taken back.
        end(true);
        start();
        for (int round = 0; code != null && round < MAX_ROUNDS; round++) {
            Set<Address> causes = new HashSet<>();
            try {
                makeFunctionsHandedOver();
                AddressSet changed = changedOf(before);
                if (changed.isEmpty()) {
                    undone = refused.size();
                    return;
                }
                for (Address entry : handedOver.keySet()) {
                    Function made = currentProgram.getFunctionManager().getFunctionAt(entry);
                    if (changed.contains(entry) || made != null && made.getBody().intersects(changed)) causes.add(entry);
                }
            } catch (RuntimeException e) {
                printerr("PrybarGhidraExport: functions that are only handed over were not made: " + e);
            }
            undone = Math.max(1, refused.size() + handedOver.size());
            end(false);
            start();
            handedOver.clear();
            places.clear();
            printerr("PrybarGhidraExport: new functions changed others and were taken back: " + causes);
            if (causes.isEmpty()) break;
            refused.addAll(causes);
        }
        if (!changedOf(before).isEmpty()) throw new IllegalStateException("The functions that Ghidra found were changed.");
    }

    /** The code of all functions that do not have the same code as before. */
    private AddressSet changedOf(Map<Address, AddressSetView> before) {
        AddressSet changed = new AddressSet();
        for (Map.Entry<Address, AddressSetView> one : before.entrySet()) {
            Function now = currentProgram.getFunctionManager().getFunctionAt(one.getKey());
            if (now != null && now.getBody().hasSameAddresses(one.getValue())) continue;
            changed.add(one.getKey());
            changed.add(one.getValue());
        }
        return changed;
    }

    /**
     * The places that look like the beginning of code, but are in no function. The code shows only their address. Those that
     * were taken back are not among them.
     */
    private void writeWithoutFunction(Writer w) throws IOException {
        StringJoiner found = new StringJoiner(",", "[", "]");
        for (Map.Entry<Address, Set<Address>> place : places.entrySet()) {
            Address at = place.getKey();
            if (refused.contains(at) || currentProgram.getFunctionManager().getFunctionContaining(at) != null || !looksLikeCode(at)) continue;
            StringJoiner by = new StringJoiner(",", "[", "]");
            for (Address entry : place.getValue()) by.add(q("0x" + entry.toString(false)));
            found.add("{\"address\":" + q("0x" + at.toString(false)) + ",\"handedOverBy\":" + by + "}");
        }
        w.write("\"addressesWithoutFunction\":" + found + ",");
    }

    private boolean looksLikeCode(Address place) {
        // What lies inside of a function, such as the code behind a catch, is no function of its own.
        if (noCode.contains(place) || code.isInside(place)) return false;
        if (currentProgram.getListing().getInstructionContaining(place) != null) return true;
        return currentProgram.getListing().getDefinedDataContaining(place) == null && !code.isData(place)
            && new PseudoDisassembler(currentProgram).isValidSubroutine(place, true, false);
    }

    private void makeFunctionsHandedOver() throws CancelledException {
        Deque<Function> open = new ArrayDeque<>();
        for (Function f : currentProgram.getFunctionManager().getFunctions(true)) open.add(f);
        while (!open.isEmpty()) {
            Function f = open.removeFirst();
            // What handles an exception gives the runtime the place where its function goes on.
            if (f.isThunk() || f.getName().startsWith("Catch") || f.getName().startsWith("Unwind@")) continue;
            for (Instruction i : currentProgram.getListing().getInstructions(f.getBody(), true)) {
                monitor.checkCancelled();
                Address target = addressIn(i);
                if (target == null || isForExceptions(i)) continue;
                places.computeIfAbsent(target, t -> new TreeSet<>()).add(f.getEntryPoint());
                handOver(target, f, open);
                Function made = currentProgram.getFunctionManager().getFunctionAt(target);
                if (made != null && !known.contains(target)) handOverBehind(made, f, open);
            }
        }
        // For the texts, the tables of switches and the calls in the new code.
        if (!handedOver.isEmpty()) analyzeChanges(currentProgram);
    }

    /** A stub that only jumps leads to the function that is meant. A function can also begin with a jump, to the condition of its loop. */
    private void handOverBehind(Function made, Function by, Deque<Function> open) throws CancelledException {
        Address behind = jumpsTo(made.getEntryPoint());
        AddressSetView body = made.getBody();
        Address last = currentProgram.getListing().getInstructionAt(made.getEntryPoint()).getMaxAddress();
        if (behind == null || behind.equals(made.getEntryPoint()) || last.next() != null && body.contains(last.next())) return;
        try {
            // Its body goes to the function that is meant, if there is one.
            if (body.contains(behind)) made.setBody(new AddressSet(made.getEntryPoint(), last));
            handOver(behind, by, open);
            Function meant = currentProgram.getFunctionManager().getFunctionAt(behind);
            if (meant == null) made.setBody(body);
            else if (!made.isThunk()) made.setThunkedFunction(meant);
        } catch (OverlappingFunctionException e) {
            throw new IllegalStateException(e);
        }
    }

    private void handOver(Address target, Function by, Deque<Function> open) throws CancelledException {
        if (!handedOver.containsKey(target)) {
            Function made = refused.contains(target) || !code.canBegin(target) ? null : makeFunction(target);
            if (made == null) return;
            handedOver.put(target, new LinkedHashSet<>());
            open.add(made);
        }
        handedOver.get(target).add(by);
    }

    /** Where the function goes on when its first instruction is a jump to a fixed place. */
    private Address jumpsTo(Address entry) {
        Instruction i = currentProgram.getListing().getInstructionAt(entry);
        return i != null && i.getMnemonicString().equals("JMP") && !i.getFlowType().isComputed() && i.getFlows().length == 1 ? i.getFlows()[0] : null;
    }

    /** Where the instruction leads. A jump through an address in a table of imports leaves the program, and the table is no code. */
    private List<Address> flowsOf(Instruction i) {
        List<Address> flows = new ArrayList<>(List.of(i.getFlows()));
        if (i.getFlowType().isComputed()) flows.removeIf(to -> !isCode(to));
        return flows;
    }

    private boolean isCode(Address address) {
        MemoryBlock block = currentProgram.getMemory().getBlock(address);
        return block != null && block.isExecute();
    }

    /** The address of code that the instruction stores, hands over or keeps; null when it does nothing of that. */
    private Address addressIn(Instruction i) {
        if (!i.getFlowType().isFallthrough()) return null;
        int size = currentProgram.getDefaultPointerSize();
        for (PcodeOp op : i.getPcode()) {
            Varnode value = op.getOpcode() == PcodeOp.COPY ? op.getInput(0) : op.getOpcode() == PcodeOp.STORE ? op.getInput(2) : null;
            if (value == null || !value.isConstant() || value.getSize() != size) continue;
            Address address;
            try {
                address = currentProgram.getAddressFactory().getDefaultAddressSpace().getAddress(value.getOffset());
            } catch (AddressOutOfBoundsException e) {
                continue;
            }
            MemoryBlock block = currentProgram.getMemory().getBlock(address);
            if (block != null && block.isExecute() && block.isInitialized() && isAddress(i, address)) return address;
        }
        return null;
    }

    /** Whether the number in the instruction is an address and not only looks like one. */
    private boolean isAddress(Instruction i, Address address) {
        if (i.getMnemonicString().equals("LEA")) return true;
        RelocationTable relocations = currentProgram.getRelocationTable();
        // Windows has to correct each address when it loads the program elsewhere, so a file that lists them lists them all.
        if (relocations.getSize() > 0) return relocations.getRelocations(new AddressSet(i.getMinAddress(), i.getMaxAddress())).hasNext();
        for (Reference r : i.getReferencesFrom()) {
            if (r.getToAddress().equals(address)) return true;
        }
        return false;
    }

    /** What the file says about its code. */
    private static final class CodeMap {
        /** The data that a linker puts beside constants: exports, imports, debug data, thread storage, load configuration, import addresses. */
        private static final int[] CONSTANTS = { 0, 1, 6, 9, 10, 12, 13 };
        private static final int EXCEPTIONS = 3;

        private final Program program;
        private final Set<MemoryBlock> mixed = new HashSet<>();
        private final TreeMap<Address, Address> functions = new TreeMap<>();

        private CodeMap(Program program) {
            this.program = program;
        }

        /** Null when the file does not tell where its code is. */
        static CodeMap of(Program program) {
            CodeMap map = new CodeMap(program);
            for (MemoryBlock block : program.getMemory().getBlocks()) {
                // Without a list of sections, code and constants are in one part.
                if (block.getName().startsWith("segment_")) map.mixed.add(block);
            }
            if (!program.getExecutableFormat().contains("Portable Executable")) return map;
            try {
                map.readHeaders();
                return map;
            } catch (MemoryAccessException | AddressOutOfBoundsException e) {
                return null;
            }
        }

        private void readHeaders() throws MemoryAccessException {
            Memory memory = program.getMemory();
            Address base = program.getImageBase();
            Address header = base.add(memory.getInt(base.add(0x3c)) & 0xffffffffL);
            boolean isX64 = (memory.getShort(header.add(4)) & 0xffff) == 0x8664;
            Address directories = header.add(24 + (memory.getShort(header.add(24)) == 0x20b ? 112 : 96));
            int count = memory.getInt(directories.subtract(4));
            for (int directory : CONSTANTS) {
                if (directory >= count || memory.getInt(directories.add(directory * 8L)) == 0) continue;
                MemoryBlock block = memory.getBlock(base.add(memory.getInt(directories.add(directory * 8L)) & 0xffffffffL));
                if (block != null) mixed.add(block);
            }
            if (!isX64 || count <= EXCEPTIONS) return;
            Address table = base.add(memory.getInt(directories.add(EXCEPTIONS * 8L)) & 0xffffffffL);
            int size = memory.getInt(directories.add(EXCEPTIONS * 8L + 4));
            for (int at = 0; at + 12 <= size; at += 12) {
                functions.put(base.add(memory.getInt(table.add(at)) & 0xffffffffL), base.add(memory.getInt(table.add(at + 4)) & 0xffffffffL));
            }
        }

        /**
         * Whether a function can begin there. A part of the program that also holds constants says nothing about it, because
         * bytes of a table can look like instructions. In 64-bit programs of Windows a table has the place of each function
         * that uses the stack, so what lies inside of one, such as the code behind a catch, is no function.
         */
        boolean canBegin(Address entry) {
            return !mixed.contains(program.getMemory().getBlock(entry)) && !isData(entry) && !isInside(entry);
        }

        /** Whether the place is behind the beginning of a function in the table. */
        boolean isInside(Address place) {
            Map.Entry<Address, Address> around = functions.lowerEntry(place);
            return around != null && place.compareTo(around.getValue()) < 0;
        }

        /** Whether the program reads or writes what is there. */
        boolean isData(Address address) {
            for (Reference r : program.getReferenceManager().getReferencesTo(address)) {
                if (r.getReferenceType().isRead() || r.getReferenceType().isWrite()) return true;
            }
            return false;
        }

        /** Whether both places are in the same function, as the table states it. */
        boolean areInOne(Address entry, Address other) {
            Map.Entry<Address, Address> around = functions.floorEntry(entry);
            return around != null && entry.compareTo(around.getValue()) < 0 && other.compareTo(around.getKey()) >= 0 && other.compareTo(around.getValue()) < 0;
        }
    }

    /**
     * 32-bit code registers what handles its exceptions at FS:[0], or gives it in EAX to a helper that does. The runtime calls
     * that, and it only leads back to the runtime. In EAX, a handler also gives back where its function goes on.
     */
    private static boolean isForExceptions(Instruction i) {
        Register to = i.getRegister(0);
        boolean isInEax = to != null && to.getName().equals("EAX");
        for (int n = 0; n < 3; n++) {
            i = i.getNext();
            if (i == null) return false;
            if (i.toString().contains("FS:[")) return true;
            if (i.getFlowType().isCall() || i.getFlowType().isTerminal()) return isInEax;
            if (isInEax && List.of(i.getInputObjects()).contains(to)) return false;
        }
        return false;
    }

    private Function makeFunction(Address entry) throws CancelledException {
        FunctionManager functions = currentProgram.getFunctionManager();
        if (functions.getFunctionContaining(entry) != null || currentProgram.getListing().getDefinedDataContaining(entry) != null) return null;
        Instruction around = currentProgram.getListing().getInstructionContaining(entry);
        if (around != null && !around.getMinAddress().equals(entry)) return null;
        Instruction above = currentProgram.getListing().getInstructionBefore(entry);
        if (above != null && entry.equals(above.getFallThrough()) && !above.getMnemonicString().equals("INT3") && !above.getMnemonicString().equals("NOP")) return null;
        DisassembleCommand code = null;
        if (around == null) {
            // It does not have to return: a thread often runs in a loop without an end.
            if (!new PseudoDisassembler(currentProgram).isValidSubroutine(entry, true, false)) return null;
            code = new DisassembleCommand(entry, null, true);
            if (!code.applyTo(currentProgram, monitor)) return null;
        }
        AddressSet body = bodyFrom(entry);
        boolean isFunction = beginsLikeFunction(entry);
        if (!isFunction) noCode.add(entry);
        try {
            if (body != null && isFunction) return functions.createFunction(null, entry, body, SourceType.DEFAULT);
        } catch (InvalidInputException | OverlappingFunctionException e) {
            // It stays what it was.
        }
        // Bytes that are no function must not lead the analysis to others.
        if (code != null && code.getDisassembledAddressSet() != null) {
            for (AddressRange range : code.getDisassembledAddressSet()) currentProgram.getListing().clearCodeUnits(range.getMinAddress(), range.getMaxAddress(), false);
        }
        return null;
    }

    /** Instructions of the system, of 16-bit programs and for decimal numbers. Compilers do not write them, but bytes of data often look like them. */
    private static final Set<String> UNUSUAL = Set.of("IN", "OUT", "HLT", "CLI", "STI", "INTO", "IRET", "IRETD", "IRETQ", "RETF", "CALLF", "JMPF",
        "LES", "LDS", "LFS", "LGS", "LSS", "ARPL", "BOUND", "AAA", "AAS", "AAD", "AAM", "DAA", "DAS", "SALC", "INSB", "INSD", "OUTSB", "OUTSD", "ICEBP", "INT1");

    private boolean isUsual(Instruction i) {
        String name = i.getMnemonicString();
        if (UNUSUAL.contains(name.contains(".") ? name.substring(0, name.indexOf('.')) : name)) return false;
        // This one ends a program that found damaged memory.
        if (name.equals("INT")) return i.getScalar(0) != null && i.getScalar(0).getUnsignedValue() == 0x29;
        for (Address target : flowsOf(i)) {
            MemoryBlock block = currentProgram.getMemory().getBlock(target);
            if (!target.isExternalAddress() && !isCode(target) && (block == null || !block.isExternalBlock())) return false;
        }
        return true;
    }

    /** Registers in which a function on x86 gets nothing from its caller. */
    private static final Set<String> GETS_NOTHING = Set.of("EAX", "EBX", "ESI", "EDI", "EBP", "RAX", "RBX", "RSI", "RDI", "RBP", "R10", "R11", "R12", "R13", "R14", "R15");

    /**
     * Whether the first instructions use only what a function can get. Bytes of data do not care about that, and neither does
     * a part of a function, such as the code behind a catch, which uses the variables of the function around it.
     */
    private boolean beginsLikeFunction(Address entry) {
        if (!currentProgram.getLanguage().getProcessor().toString().equals("x86")
            || !currentProgram.getCompilerSpec().getCompilerSpecID().getIdAsString().startsWith("windows")) return true;
        Set<String> written = new HashSet<>();
        Address first = jumpsTo(entry);
        if (first != null && currentProgram.getFunctionManager().getFunctionAt(first) != null) return true;
        if (first != null && !code.canBegin(first) && !code.areInOne(entry, first)) return false;
        Instruction i = currentProgram.getListing().getInstructionAt(first == null ? entry : first);
        while (i != null) {
            String name = i.getMnemonicString();
            boolean isSaved = name.equals("PUSH") && i.getRegister(0) != null || name.equals("MOV") && i.getRegister(1) != null && i.getDefaultOperandRepresentation(0).contains("SP");
            // "XOR EAX,EAX" and "MOV EDI,EDI" need no value, and "OR EAX,-1" gives the same for each.
            boolean needsNone = i.getNumOperands() == 2 && i.getRegister(0) != null && (i.getRegister(0).equals(i.getRegister(1))
                || name.equals("OR") && i.getScalar(1) != null && i.getScalar(1).getSignedValue() == -1);
            // The long forms of "NOP", which stand before a loop, name registers but do not read them.
            if (!isSaved && !needsNone && !name.equals("NOP")) {
                for (Object o : i.getInputObjects()) {
                    if (o instanceof Register r && GETS_NOTHING.contains(nameOf(r)) && !written.contains(nameOf(r))) return false;
                }
            }
            for (Object o : i.getResultObjects()) {
                if (o instanceof Register r) written.add(nameOf(r));
            }
            if (!i.getFlowType().isFallthrough()) return true;
            i = i.getNext();
        }
        return true;
    }

    private static String nameOf(Register register) {
        return register.getBaseRegister().getName();
    }

    /** The code that begins here; null when it goes on where no code is, or into the middle of a function. */
    private AddressSet bodyFrom(Address entry) throws CancelledException {
        AddressSet body = new AddressSet();
        Deque<Address> open = new ArrayDeque<>(List.of(entry));
        boolean ends = false;
        while (!open.isEmpty()) {
            monitor.checkCancelled();
            Address at = open.removeFirst();
            if (body.contains(at)) continue;
            Instruction i = currentProgram.getListing().getInstructionAt(at);
            if (i == null || currentProgram.getFunctionManager().getFunctionContaining(at) != null) return null;
            if (!isUsual(i)) {
                noCode.add(entry);
                return null;
            }
            body.add(i.getMinAddress(), i.getMaxAddress());
            Address next = i.getFallThrough();
            if (next != null) open.add(next);
            else ends = true;
            if (i.getFlowType().isCall()) continue;
            for (Address target : flowsOf(i)) {
                // The last call of a function can be a jump.
                if (currentProgram.getFunctionManager().getFunctionAt(target) == null) open.add(target);
            }
        }
        return ends ? body : null;
    }

    // ── Values of formatted texts ───────────────────────────────────────────────

    /**
     * Ghidra gives a function with a variable number of arguments only its fixed ones, and then the others are missing in each
     * call. For the calls whose text has places for values, and in which the machine code shows each of these values, this
     * tells the decompiler how many there are. It never makes a function variable as a whole: the decompiler would then
     * guess the number at each call, and takes what an earlier call left on the stack for a value.
     */
    private final class CallValues {
        private static final int MAX_STEPS = 2000;
        private static final int MAX_TEXT = 4000;
        private static final Pattern PLACE = Pattern.compile("%(?<flags>[-+ #0]*)(?<width>\\*|[0-9]*)(?:\\.(?<precision>\\*|[0-9]*))?(?<length>hh|h|ll|l|I64|I32|I|j|z|t|w|)(?<type>[diuoxXcCsSpeEfFgGaA])");

        private final Listing listing = currentProgram.getListing();
        private final int size = currentProgram.getDefaultPointerSize();
        private final boolean is64 = size == 8;
        private final DecompInterface decomp = new DecompInterface();
        private boolean isOpen;

        void add() throws CancelledException {
            if (!currentProgram.getLanguage().getProcessor().toString().equals("x86") || size != 4 && size != 8
                || !currentProgram.getCompilerSpec().getCompilerSpecID().getIdAsString().startsWith("windows")) return;
            try {
                for (Function f : currentProgram.getFunctionManager().getFunctions(true)) {
                    monitor.checkCancelled();
                    int fixed = f.isThunk() || f.hasVarArgs() ? 0 : fixedArguments(f);
                    if (fixed > 0) addTo(f, fixed);
                }
            } finally {
                decomp.dispose();
            }
        }

        /** How many arguments stand before those that the function reads through an address; 0 when it does not do that. */
        private int fixedArguments(Function f) {
            // The caller has to clean the stack, because only it knows how much it handed over.
            if (!is64 && f.getStackPurgeSize() != 0) return 0;
            Set<Integer> taken = new HashSet<>();
            Set<Integer> stored = new HashSet<>();
            Set<Integer> used = new HashSet<>();
            for (Instruction i : listing.getInstructions(f.getBody(), true)) {
                for (Reference r : i.getReferencesFrom()) {
                    if (!(r instanceof StackReference s) || s.getStackOffset() < size) continue;
                    int argument = (s.getStackOffset() - size) / size;
                    if (i.getMnemonicString().equals("LEA")) taken.add(argument);
                    else if (is64 && argument < 4 && i.getMnemonicString().equals("MOV") && r.getOperandIndex() == 0 && i.getRegister(1) == registerOf(argument)) stored.add(argument);
                    else used.add(argument);
                }
            }
            if (taken.size() != 1) return 0;
            int first = taken.iterator().next();
            for (int n = first; is64 && n < 4; n++) {
                if (!stored.contains(n)) return 0;
            }
            return used.stream().anyMatch(n -> n >= first) ? 0 : first;
        }

        private Register registerOf(int argument) {
            return currentProgram.getRegister(new String[] { "RCX", "RDX", "R8", "R9" }[argument]);
        }

        private void addTo(Function f, int fixed) throws CancelledException {
            List<Address> entries = new ArrayList<>(List.of(f.getEntryPoint()));
            Address[] stubs = f.getFunctionThunkAddresses(true);
            if (stubs != null) entries.addAll(List.of(stubs));
            FunctionPrototype prototype = null;
            for (Address entry : entries) {
                for (Reference r : currentProgram.getReferenceManager().getReferencesTo(entry)) {
                    monitor.checkCancelled();
                    Instruction call = listing.getInstructionAt(r.getFromAddress());
                    Function caller = currentProgram.getFunctionManager().getFunctionContaining(r.getFromAddress());
                    if (call == null || caller == null || caller.isThunk() || !isCallOrLast(call)) continue;
                    List<DataType> values = valuesOf(call, fixed);
                    if (values == null) continue;
                    if (prototype == null) {
                        if (!isOpen && !(isOpen = decomp.openProgram(currentProgram))) return;
                        DecompileResults result = decomp.decompileFunction(f, 60, monitor);
                        if (result == null || result.getHighFunction() == null) return;
                        prototype = result.getHighFunction().getFunctionPrototype();
                    }
                    write(caller, call.getAddress(), prototype, fixed, values);
                }
            }
        }

        private boolean isCallOrLast(Instruction i) {
            return i.getMnemonicString().equals("CALL") || is64 && i.getMnemonicString().equals("JMP");
        }

        private void write(Function caller, Address call, FunctionPrototype prototype, int fixed, List<DataType> values) {
            List<ParameterDefinition> parameters = new ArrayList<>();
            for (int n = 0; n < fixed; n++) {
                DataType type = n < prototype.getNumParams() ? prototype.getParam(n).getDataType() : null;
                // The number of slots must stay the one of the machine code.
                parameters.add(new ParameterDefinitionImpl(null, type != null && type.getLength() > 0 && type.getLength() <= size ? type : Undefined.getUndefinedDataType(size), null));
            }
            int place = fixed;
            for (DataType value : values) {
                parameters.add(new ParameterDefinitionImpl(null, !is64 && value.getLength() == 8 && place % 2 != 0 ? packed(value) : value, null));
                place += is64 ? 1 : value.getLength() / size;
            }
            FunctionDefinitionDataType signature = new FunctionDefinitionDataType("call", currentProgram.getDataTypeManager());
            signature.setArguments(parameters.toArray(new ParameterDefinition[0]));
            DataType result = prototype.getReturnType();
            // A caller can use what the engine did not see the function give back.
            signature.setReturnType(result == null || result.getLength() <= 0 || result instanceof VoidDataType ? Undefined.getUndefinedDataType(size) : result);
            try {
                signature.setCallingConvention(is64 ? "__fastcall" : "__cdecl");
                HighFunctionDBUtil.writeOverride(caller, call, signature);
            } catch (InvalidInputException e) {
                // The call stays as it is.
            }
        }

        /**
         * Ghidra moves a value of 8 bytes on to the next multiple of 8 and would then show the wrong values, but compilers for
         * 32 bits do not do that. A structure can say so.
         */
        private DataType packed(DataType value) {
            StructureDataType packed = new StructureDataType(value == DoubleDataType.dataType ? "packed_double" : "packed_int64", 0);
            packed.setExplicitPackingValue(4);
            packed.add(value);
            return packed;
        }

        /** The types of the values that the call hands over behind the fixed arguments; null when that is not certain. */
        private List<DataType> valuesOf(Instruction call, int fixed) throws CancelledException {
            Instruction[] text = new Instruction[1];
            if (!areWritten(call, is64 ? fixed - 1 : 0, fixed, text) || text[0] == null) return null;
            Address address = constantIn(text[0]);
            List<DataType> values = address == null ? null : placesIn(address);
            if (values == null || values.isEmpty() && !is64) return null;
            int last = fixed;
            for (DataType value : values) last += is64 ? 1 : value.getLength() / size;
            if (!values.isEmpty() && !areWritten(call, is64 ? fixed : 0, last, null)) return null;
            if (is64) return areWritten(call, last, last + 1, null) ? null : values;
            int cleaned = cleanedAfter(call);
            if (cleaned < last * size) return null;
            // There are more values than places, so the text does not say what the function does with them.
            return cleaned > last * size && areWritten(call, 0, last + 1, null) ? null : values;
        }

        private Address constantIn(Instruction i) {
            for (PcodeOp op : i.getPcode()) {
                Varnode value = op.getOpcode() == PcodeOp.COPY ? op.getInput(0) : op.getOpcode() == PcodeOp.STORE ? op.getInput(2) : null;
                if (value != null && value.isConstant() && value.getSize() == size) {
                    try {
                        return currentProgram.getAddressFactory().getDefaultAddressSpace().getAddress(value.getOffset());
                    } catch (AddressOutOfBoundsException e) {
                        return null;
                    }
                }
            }
            return null;
        }

        // ── The text ─────────────────────────────────────────────────────────

        /** A type for each value that printf takes for the text; null when there is no text, or a sign % in it is not certain. */
        private List<DataType> placesIn(Address address) {
            MemoryBlock block = currentProgram.getMemory().getBlock(address);
            if (block == null || !block.isInitialized() || block.isWrite()) return null;
            String text = textAt(address, 1);
            boolean isWide = text == null || text.length() < 2;
            if (isWide) {
                String wide = textAt(address, 2);
                if (wide != null) text = wide;
            }
            if (text == null) return null;
            List<DataType> values = new ArrayList<>();
            int at = 0;
            while ((at = text.indexOf('%', at)) >= 0) {
                if (text.startsWith("%%", at)) {
                    at += 2;
                    continue;
                }
                Matcher place = PLACE.matcher(text).region(at, text.length());
                // In "100% sure", the place is most likely none that the writer of the program meant.
                if (!place.lookingAt() || place.group("flags").contains(" ")) return null;
                for (String star : List.of(place.group("width"), nullToEmpty(place.group("precision")))) {
                    if (star.endsWith("*")) values.add(IntegerDataType.dataType);
                }
                values.add(typeOf(place.group("type").charAt(0), place.group("length"), isWide));
                at = place.end();
            }
            return values;
        }

        private DataType typeOf(char type, String length, boolean isWide) {
            boolean isLong = length.equals("ll") || length.equals("I64") || length.equals("j") || is64 && List.of("I", "z", "t").contains(length);
            switch (type) {
                case 'e': case 'E': case 'f': case 'F': case 'g': case 'G': case 'a': case 'A':
                    return DoubleDataType.dataType;
                case 's': case 'S':
                    // The capital letter means the other kind of text.
                    boolean isWideValue = length.startsWith("h") ? false : length.equals("l") || length.equals("w") || isWide == (type == 's');
                    return new PointerDataType(isWideValue ? WideCharDataType.dataType : CharDataType.dataType, size);
                case 'p':
                    return new PointerDataType(VoidDataType.dataType, size);
                case 'u': case 'x': case 'X': case 'o':
                    return isLong ? UnsignedLongLongDataType.dataType : UnsignedIntegerDataType.dataType;
                default:
                    return isLong ? LongLongDataType.dataType : IntegerDataType.dataType;
            }
        }

        private String textAt(Address address, int bytes) {
            StringBuilder text = new StringBuilder();
            try {
                for (int n = 0; n < MAX_TEXT; n++) {
                    Address at = address.add((long) n * bytes);
                    int c = bytes == 1 ? currentProgram.getMemory().getByte(at) & 0xff : currentProgram.getMemory().getShort(at) & 0xffff;
                    if (c == 0) return n == 0 ? null : text.toString();
                    text.append((char) c);
                }
            } catch (MemoryAccessException | AddressOutOfBoundsException e) {
                // It goes beyond the data of the file.
            }
            return null;
        }

        // ── The machine code ─────────────────────────────────────────────────

        /**
         * @param at The instruction behind the one to look at next.
         * @param top Where the stack ends there, from where it ends at the call.
         * @param found The arguments that were written between there and the call.
         * @param isCleaned Whether the next change of the stack takes something away.
         */
        private record State(Instruction at, long top, Set<Integer> found, boolean isCleaned) { }

        /**
         * Whether each of these arguments is written for this call on every way to it. An argument that was written before
         * another call does not count when that call can be the one that gets it. A register does not count when anything reads it
         * before the call. So nothing that is only left from earlier code is taken for a value. All code between the first of
         * them and the call has to lead to the call: otherwise a value can also belong to another call, which would lose it.
         *
         * @param writer Gets the instruction that writes the last one, when it is the same on every way.
         */
        private boolean areWritten(Instruction call, int first, int end, Instruction[] writer) throws CancelledException {
            Function around = currentProgram.getFunctionManager().getFunctionContaining(call.getAddress());
            // The jump to the last function leaves no place for more arguments than registers.
            if (is64 && end > 4 && !call.getMnemonicString().equals("CALL")) return false;
            Deque<State> open = new ArrayDeque<>(List.of(new State(call, 0, Set.of(), false)));
            Set<State> seen = new HashSet<>();
            Set<Address> passed = new HashSet<>(Set.of(call.getAddress()));
            Set<Address> next = new HashSet<>();
            for (int steps = 0; !open.isEmpty(); steps++) {
                monitor.checkCancelled();
                State state = open.removeFirst();
                if (!seen.add(state)) continue;
                List<Instruction> before = before(state.at(), around);
                if (steps > MAX_STEPS || before.isEmpty()) return false;
                for (Instruction i : before) {
                    State earlier = is64 ? step64(i, state, first, end) : step32(i, state, end);
                    if (earlier == null) return false;
                    passed.add(i.getAddress());
                    if (i.getFallThrough() != null) next.add(i.getFallThrough());
                    if (i.getFlowType().isJump()) next.addAll(List.of(i.getFlows()));
                    if (writer != null && earlier.found().contains(end - 1) && !state.found().contains(end - 1)) {
                        if (writer[0] != null && !writer[0].equals(i)) return false;
                        writer[0] = i;
                    }
                    if (earlier.found().size() < end - first) open.add(earlier);
                }
            }
            return passed.containsAll(next);
        }

        /** The instructions after which this one can run; empty when one of them is not known. */
        private List<Instruction> before(Instruction i, Function around) {
            List<Instruction> before = new ArrayList<>();
            if (i.getAddress().equals(around.getEntryPoint())) return before;
            Address above = i.getFallFrom();
            if (above != null) {
                Instruction one = listing.getInstructionAt(above);
                if (one == null) return List.of();
                before.add(one);
            }
            for (Reference r : currentProgram.getReferenceManager().getReferencesTo(i.getAddress())) {
                if (!r.getReferenceType().isFlow()) continue;
                Instruction from = listing.getInstructionAt(r.getFromAddress());
                if (from == null || !around.getBody().contains(r.getFromAddress()) || !r.getReferenceType().isJump()) return List.of();
                before.add(from);
            }
            return before;
        }

        private static Set<Integer> with(Set<Integer> found, int first, long count) {
            Set<Integer> all = new TreeSet<>(found);
            for (int n = 0; n < count; n++) all.add(first + n);
            return all;
        }

        /** One instruction backwards; null when an argument that is still open cannot be followed beyond it. */
        private State step32(Instruction i, State state, int end) {
            long top = state.top();
            String name = i.getMnemonicString();
            if (i.getFlowType().isCall()) {
                Function called = calledBy(i);
                int purge = called == null ? Function.UNKNOWN_STACK_DEPTH_CHANGE : called.getStackPurgeSize();
                if (purge < 0 || purge > 1024) return null;
                boolean isKnown = purge > 0 || state.isCleaned() || called.getSignatureSource() != SourceType.DEFAULT && "__stdcall".equals(called.getCallingConventionName()) && called.getParameterCount() == 0;
                return isKnown ? new State(i, top - purge, state.found(), true) : null;
            }
            if (name.equals("PUSH")) {
                boolean isHere = top >= 0 && top / 4 < end && !state.found().contains((int) (top / 4));
                return new State(i, top + 4, isHere ? with(state.found(), (int) (top / 4), 1) : state.found(), false);
            }
            if (name.equals("POP") && !isStack(i.getRegister(0))) return new State(i, top - 4, state.found(), true);
            if ((name.equals("ADD") || name.equals("SUB")) && isStack(i.getRegister(0))) {
                Scalar by = i.getScalar(1);
                if (by == null) return null;
                long taken = name.equals("ADD") ? by.getSignedValue() : -by.getSignedValue();
                for (long n = Math.max(top, 0); n < top - taken; n += 4) {
                    if (n / 4 < end && !state.found().contains((int) (n / 4))) return null; // Nothing was written there.
                }
                return new State(i, top - taken, state.found(), taken > 0);
            }
            if (writes(i, currentProgram.getRegister("ESP"))) return null;
            Set<Integer> found = state.found();
            Long place = storedOnStack(i);
            if (place != null && top + place >= 0 && (top + place) % 4 == 0 && (top + place) / 4 < end) {
                int slot = (int) ((top + place) / 4);
                long count = Math.min(storedBytes(i) / 4, end - slot);
                if (count > 0) found = with(found, slot, count);
            }
            return new State(i, top, found, state.isCleaned());
        }

        /** The same for the four registers and the places above them. */
        private State step64(Instruction i, State state, int first, int end) {
            if (i.getFlowType().isCall() || writes(i, currentProgram.getRegister("RSP"))) return null;
            Set<Integer> found = state.found();
            for (int n = first; n < end; n++) {
                if (found.contains(n)) continue;
                if (n >= 4) {
                    Long place = storedOnStack(i);
                    if (place != null && place == n * 8L && storedBytes(i) >= 4) found = with(found, n, 1);
                    continue;
                }
                Register register = registerOf(n);
                if (writes(i, register)) {
                    if (!isOnlyResult(i, register)) return null;
                    found = with(found, n, 1);
                } else if (reads(i, register)) {
                    return null;
                }
            }
            return new State(i, 0, found, false);
        }

        private static boolean isStack(Register register) {
            return register != null && register.getName().equals("ESP");
        }

        private static boolean writes(Instruction i, Register register) {
            return holds(i.getResultObjects(), register);
        }

        private static boolean reads(Instruction i, Register register) {
            return holds(i.getInputObjects(), register);
        }

        private static boolean holds(Object[] objects, Register register) {
            for (Object o : objects) {
                if (o instanceof Register r && r.getBaseRegister().equals(register.getBaseRegister())) return true;
            }
            return false;
        }

        /** Whether the instruction sets all of the register, and no other one: a division also leaves a rest there. */
        private static boolean isOnlyResult(Instruction i, Register register) {
            boolean isWhole = false;
            for (Object o : i.getResultObjects()) {
                if (!(o instanceof Register r) || r.getBaseRegister().getMinimumByteSize() < 8) continue; // A flag.
                if (!r.getBaseRegister().equals(register)) return false;
                isWhole |= r.getMinimumByteSize() >= 4;
            }
            return isWhole;
        }

        /** Where a value is stored, from the end of the stack; null when it is stored elsewhere. */
        private Long storedOnStack(Instruction i) {
            if (i.getNumOperands() == 0 || !OperandType.isDynamic(i.getOperandType(0)) || storedBytes(i) == 0) return null;
            long place = 0;
            boolean isOnStack = false;
            for (Object o : i.getOpObjects(0)) {
                if (o instanceof Register r && !isOnStack && r.getName().equals(is64 ? "RSP" : "ESP")) isOnStack = true;
                else if (o instanceof Scalar s) place += s.getSignedValue();
                else return null;
            }
            return isOnStack ? place : null;
        }

        private static int storedBytes(Instruction i) {
            int bytes = 0;
            for (PcodeOp op : i.getPcode()) {
                if (op.getOpcode() == PcodeOp.STORE) bytes += op.getInput(2).getSize();
            }
            return bytes;
        }

        private Function calledBy(Instruction i) {
            for (Reference r : i.getReferencesFrom()) {
                Function called = r.getReferenceType().isCall() ? currentProgram.getFunctionManager().getReferencedFunction(r.getToAddress()) : null;
                if (called != null) return called.isThunk() ? called.getThunkedFunction(true) : called;
            }
            return null;
        }

        /** How many bytes the caller takes from the stack behind the call, without what it put there since; 0 when it is not certain. */
        private int cleanedAfter(Instruction call) {
            long since = 0;
            Instruction i = call;
            for (int steps = 0; steps < MAX_STEPS; steps++) {
                Address next = i.getFallThrough() != null ? i.getFallThrough() : i.getFlowType().isJump() && i.getFlows().length == 1 ? i.getFlows()[0] : null;
                i = next == null ? null : listing.getInstructionAt(next);
                if (i == null) return 0;
                String name = i.getMnemonicString();
                if (i.getFlowType().isCall()) {
                    Function called = calledBy(i);
                    int purge = called == null ? Function.UNKNOWN_STACK_DEPTH_CHANGE : called.getStackPurgeSize();
                    if (purge < 0 || purge > since) return 0;
                    since -= purge;
                } else if (name.equals("PUSH")) {
                    since += 4;
                } else if (name.equals("ADD") && isStack(i.getRegister(0))) {
                    return i.getScalar(1) == null ? 0 : (int) Math.max(0, i.getScalar(1).getSignedValue() - since);
                } else if (name.equals("POP") && since == 0) {
                    // Small amounts are taken into a register that no function has to keep.
                    int popped = 0;
                    while (i != null && i.getMnemonicString().equals("POP") && i.getRegister(0) != null && List.of("EAX", "ECX", "EDX").contains(i.getRegister(0).getName())) {
                        popped += 4;
                        i = i.getNext();
                    }
                    return popped;
                } else if (name.equals("POP")) {
                    since -= 4;
                } else if (writes(i, currentProgram.getRegister("ESP"))) {
                    return 0;
                }
            }
            return 0;
        }
    }

    private static String nullToEmpty(String s) {
        return s == null ? "" : s;
    }

    private static String q(String s) {
        if (s == null) return "null";
        StringBuilder sb = new StringBuilder(s.length() + 2);
        sb.append('"');
        for (int i = 0; i < s.length(); i++) {
            char c = s.charAt(i);
            switch (c) {
                case '"': sb.append("\\\""); break;
                case '\\': sb.append("\\\\"); break;
                case '\n': sb.append("\\n"); break;
                case '\r': sb.append("\\r"); break;
                case '\t': sb.append("\\t"); break;
                default:
                    if (c < 0x20 || c == 0x7F) {
                        sb.append(String.format("\\u%04x", (int) c));
                    } else {
                        sb.append(c);
                    }
            }
        }
        sb.append('"');
        return sb.toString();
    }
}
