# Prybar.Specification

The specification of an analyzed application: facts with their evidence, and the features, requirements, design
entries, tests and questions that rest on them. `SpecStore` keeps it in the `spec` folder of a project: `spec.json`
holds the specification and is written again by each run, `answers.json` holds what the owner said.

`FactsRun` is `prybar spec facts`: it copies the source and settings with credentials hidden to `spec/evidence`, reads the
facts from these copies, and gives a fact that was found before its earlier id (`FactMerger`).

`program.txt` holds what the metadata of the program says, one fact in each line, and last what it says about its own
build: `ProgramBuild` in `Prybar.Native` reads the path of the PDB file, the processor, whether it was optimized, and the
product, company, copyright and description. The program is read and never loaded. The name of a user in the path is
replaced by `(user)` before anything is stored, also where it is another folder or the name of the file. What is missing gives no line, and what is damaged a note.
A company, copyright or product that a template of Visual Studio writes has a limitation, and so has a build that is not
optimized: that is no proof of a Debug configuration.

A native program has no source, so its pseudocode is the evidence (`PseudocodeCopies`): one file for each function in
`pseudocode/<program>/`, with a head, an empty line and the pseudocode. The head says where the name comes from, whether the
code is the program's own, what it calls, and which texts lie behind the addresses in the code (`PeImage`). Every value is one
line, so that no name or text of the program can look like another line. Library code is not copied unless it can hold own
code; `functions.txt` in the same folder names what was left out and why. A native library of a .NET program is not copied.
`WindowsCalls` in `Prybar.Export` knows the functions of Windows that say what a program works with, and the names of their
parameters. The redaction of pseudocode uses it too.

The menus, dialogs, shortcut keys and strings in the resources of a native program and of its own libraries are in
`resources/<program>/` (`PeImage.Resources`, `ResourceCopies`), one item in each line: what it belongs to, a colon, and what it
says. A number is there in decimal and in hex, because the pseudocode has the command of a menu in hex. The default text of a
box for a password is hidden, and so is a text that some function uses as a password. `ResourceFacts` makes a fact of each line,
of 500 in each file at most, and `ResourceChanges` compares them with the build before. What was a fact before keeps its place
among the 500. With several languages each line names its own, and `index.json` names a single one. A fact names it only when it
is not the main one, because ids hang on that. `MainLanguage` keeps the one of the earlier facts, whatever is new; when it is
gone from the program, all others are named. A new specification takes the one with the most lines, and of equal ones English
first and then the alphabet. A text or dialog with a number that MFC uses for its own gets a limitation when the program uses
MFC, and stays a fact. Notes name what is damaged, cut or not read.

When the program hands over addresses that look like code, but where no function was found, a note names them, each with the first
line of the copies in which it stands. The Ghidra script decides which ones these are and which functions hand them over
(`NativeBinaryInfo.AddressesWithoutFunction`); the copies are only searched for the place. An earlier Prybar stored only their number.

The last lines of `program.txt` name the libraries that a native program needs and that are no part of Windows, and whether its
header asks for a console or for windows. Where a library comes from is told by its name (`NativeProgramFiles.SourceOf`), and
so is the compiler that it belongs to (`CompilerOf`).

The function with which the C library starts a program is copied too, with an origin of its own, and gives no facts.
One that the engine did not recognize is found behind `entry` by what it calls. It has the same origin, but it was always
copied, so it still gives facts. `PseudocodeFacts.Start.cs` names the function that it calls as the main one when the call is certain. It also notes values that
the engine lost; `PseudoFlow` follows the ways through a function for that, and rather finds too many ways than too few. The questions of the analysis about missing libraries and files that
look like settings become notes, so that the agent that writes sees them, and stand in `questions.md` for the owner.

`DataFacts` reads tables and procedures from the attributes of LINQ to SQL. A procedure says what it takes and what it
gives back: a number, a value, or rows with their columns. Where the code does not describe it, or a line is hidden, the
fact says so, also for a result column without a name. "; " separates the parts of a value; in a name it has a backslash
before it (`FactParts`). A table or procedure is not left out because another text has its name: it then says that a text
names it. `Reach` says for each use whether anything leads from the entry point to it. It counts a call by name for every
method with this name, so it finds too much rather than too little, and with reflection it says that it cannot tell.

Equal texts in one member are one fact. It says how many of the calls end the line after the text, when not all do.

`ProgramFacts` makes one fact of all errors of one kind in code that a tool wrote, such as the check in the foreign keys of
LINQ to SQL classes. It has the number of places and one quote, and its subject is "generated code". Only a member that
names its tool (`[GeneratedCode]`) or has exactly that check counts, so what a person wrote stays a fact of its own.

After a new build, `CodeChanges` compares the copies of both builds member by member, without comments and white space,
before the earlier ones are replaced. The entries with facts in changed code are kept in `review` of `spec.json` in the
same save as the facts, until a draft sends them again (`EntryReviews`). `goneWithoutChange` has
the facts that are gone for another reason than a change of the program, so that no message blames the program for it.

In a native program each build has other addresses, so `NativeBuilds` compares the tokens of a function without them. A text
behind an address takes its place. `NativeChanges` makes the same lists from it that `CodeChanges` makes for C#, and
`AgentQuotes` finds a quote again in the same way. It gives a quote up when two places are possible or an address in it is
not known, because a wrong place is worse than a lost fact.

What pairs two functions:

- a real name with the same signature
- for the others, equal code, in which every address leads to the function that belongs there, or to data that most other
  functions agree on
- for equal ones, a reason: two callers, or a function that only one of them calls and nobody else. One caller is enough for
  the last one that is left, because a single caller can have changed what it calls
- for a short function without a real name, a reason too, also when no other one has its code: a caller, or a text or a called
  function that no other function uses in either build
- no reason, from 80 tokens on (`ShortCode`), or when everything in the code is known: each address leads to a function that
  is paired already, or to data that at least two paired functions agree on. Then the last one that is left does the same as
  before, whichever function it is

What never does:

- what other functions use too, as data always is when it is known: a function that came for one that is gone can use it as well
- everything being known, for a function without any address when another one has its code, or for one whose pseudocode is not
  complete or has a hidden value
- code of another engine, which writes the same code in another way. Then nothing is compared

Without a reason that is needed, the facts are lost and the function is in `lastBuild.uncertain`. The callers of functions that
nobody can tell apart are in `lastBuild.unsure`. Both are hints, not changes.

Known limits:

- Values behind an address (numbers, tables, texts that Prybar cannot read) are not compared. `lastBuild.limit` says so after
  each comparison.
- A number in the address range that is neither a function nor a text, and that no other function confirms, counts as a number:
  when it differs, the function changed. So an address in an argument, a comparison or a value that is stored shows its
  function as changed.
- One that the code reads, writes, calls or turns into a pointer is an address like any other, also when it is added inside a
  cast to a pointer (`*(uint *)(param_1 + 0x404040)`). A change of such an offset is not listed.
- When a function was replaced by one with equal code, and its only caller calls the new one at the same place, that caller
  counts as a reason. A replacement from 80 tokens on needs none. In both cases the new one gets the facts.
- A helper or a text that only the old function used, and only the new one uses now, counts as a reason.
- Another user of a text is not seen when its function is not in the evidence, such as a library function.
- Pseudocode that the engine calls complete can still have unknown arguments.
- When the address range of one build is not known, the one of the other build is used.

The four documents are written by `SpecDocuments`; what is different for a native program is in `DesignDocument.Native.cs` and
where `DocumentParts.Native` is asked. `questions.md` has the whole text of every question. `prd.md` has it
once at most, so that it stays short: a question about several defects is one item with all of them, and "Not known" has
ids and titles only.

The words of the owner are a quotation in which only the signs are escaped that Markdown would take for its own
(`OwnerWords`). No other text can begin a line, except in a block of code: a `given`, `when` or `then` with line breaks is
shown there exactly. What three or more tests begin with stands once at the top of `test-plan.md` (`StartingStates`).

When an assembly of the program had C# source before and has none now, the command refuses and changes nothing.
`--accept-missing` goes on and gives up the facts from its code with their ids. The same goes for the pseudocode of a
native program and its libraries; what counts is whether the function of a fact would still be copied. A native program without any
pseudocode is refused also when no facts would be lost, and in the first run the option does not help. The message names
the functions without pseudocode and their facts, and such facts have the reason `noPseudocode` in `goneWithoutChange`.

`OtherAnalysis` refuses in the same way when facts would be gone because another engine wrote the pseudocode, the list of
functions was cut earlier, or a debug file came or went. It compares the earlier copies with the new ones: the line
`pseudocode:` in `program.txt` or `libraries/`, and the names from a debug file in the heads. Such facts have the reason
`otherAnalysis`.

Functions without a name share one subject, so a fact such as a message does not say which one it is in. `NativeBuilds.Follow`
shows it at its place in the function that it was found in. When nobody can tell which one that is, the fact keeps its id, because
the text is still in the program, and the entries on it go into `review`.

`PseudocodeFile` splits pseudocode into tokens, calls and statements. It is no parser of C: it reads the text once from its
start to its end, so no file can make it slow. A quote from pseudocode is whole lines with a whole statement in them and no piece of
another one, and its subject is the function in the head of the file. After a new run it is looked for in the function with this name, or in all
functions of the program when the engine made up the name; of another build, `NativeBuilds` finds it. When the engine writes the same
program in another way, `RewrittenCode` looks for the same tokens in the same order. It accepts only more arguments at the end of a call, other
numbers of local variables (each stays one variable), casts, comments, and `FUN_` for `&LAB_`. With any other difference the quote is lost, and so is a single line without a text, number or call, such as `return;`, that stands in several places. Nothing from pseudocode is an observation (`EntryRules`).

A function that the engine found only because its address is handed over has `handed over by` in its head. It is copied last, and its facts have a
subject of their own, so a newer engine script adds facts but changes none. Texts of 1 to 3 characters are too short for the list of
texts in the head. They stand in a comment at the end of the line that uses their address, only from data that the program cannot change, and no fact is made
from them. A number can look the same, so the comment says "can be", and there is none where the code takes the address as one of a number. A
new build with another short text has changed code, unless the earlier evidence is from a Prybar that did not write them. `program.txt` and the files in `libraries/` say `with short texts` when they were written.

`PseudocodeFacts` reads from it what the program asks of Windows, its messages, exit codes and other texts, and the calls of
`main` or `WinMain` in the order of the text. What the engine did not find is "(not known)", and what the call
gets from a variable or an expression, into which the code can have put a fixed value before, is "(a variable or expression)". A fact has no address and no name that was made from one, because its id must stay in
the next build: such a function is an "unnamed function", and equal facts of several of them are one. A text of up to 4000
characters is given whole, from the head where the code has only its address or its beginning.

Some functions of Windows take a password, and only its place in the call shows what it is. `PasswordTexts` finds these texts
when the copies are made. A text that is itself the argument, or a branch of `?:` in it, is hidden in every function of the
same program that has it. A text that only helps to make or choose the password, as in `ReadSetting("Login")` or
`strcmp(mode,"open") == 0`, is hidden at its place alone, because such words stand everywhere. A fact that rests on a hidden
line is left out with a note.

A text is a password, too, when a format puts it behind the name of one (`sprintf(out,"UID=%s;PWD=%s","...","...")`), and when
the registry gets it under such a name (`RegSetValueExA(key,"Password",0,1,"...",9)`). `PasswordWords` hides each known
password as a whole word inside longer texts of the code, in the lines `text at` and in the resources. Short and ordinary
words are not looked for there: from 4 characters with letters and digits, 8 for a plain word, 6 for all others. A word such
as "password" is not, but with a digit it is. A value of the registry made of letters alone is hidden at its own place only.

This does not find every password. Unless their form or a name beside them shows what they are, these stay visible in the
copies, in facts and to agents, and the list is not complete:

- one that a call gets through a variable, as in `pcVar1 = "..."; LogonUserA(user,domain,pcVar1,2,0,&token);`, or that is put together in an array
- one in a call through a pointer, because the code does not say which function that is
- one inside another call, as in `Decode("...")`, `CString("...")` or another constructor, where the same text stands in another place of the program
- one that is compared, as in `strcmp(typed,"...") == 0`
- one in a command line, as in `system("net use V: ... /user:panel")` or `ShellExecuteA(0,0,"tool.exe","-U panel -P ...",0,0)`
- one in a format without a telling name, as in `sprintf(out,"%s/%s@plant","panel","...")`
- one for a function that `WindowsCalls` does not know: of another library, of the program itself, or one that takes it in a structure, such as `NetUserAdd` and `CredWriteA`
- one that only stands in the resources, such as in the string table
- a copy of one that the code names by an ordinary label, as in `LogonUserA(user,domain,_data,2,0,&token)`, or that has less than 4 characters

So read the copies in `pseudocode/` and `resources/`, `spec.json` and the documents before you share them.

`OwnerRun` stores what the owner says with `prybar spec answer`, `correct` and `decide`. Only these commands write
`answers.json`. The words are stored exactly as given, also a credential in them; only what is printed is redacted.
`EffectiveSpec` puts them together with the entries: a corrected entry has the owner's text and is confirmed. An answer,
a correction and a decision each hold the facts behind the entry at that time, and a decision also its title and text. When
one of them is gone or another one now, the owner is asked again, and the same words confirm what they said.

`lastBuild` holds what the last new build changed in the code (`CodeChanges`), so that a second `spec facts` shows it again.
It also names entries on members that call a changed method. They are a hint, and nothing waits for them.

Entries on code that a new build changed are in `review` (`EntryReviews`) until a draft sends them again. Nothing that the
owner says ends this: it is what they want or know, and nobody compared the entry with the changed code by it. A corrected
entry stays confirmed, with a remark. While a review is open, a draft can change the text of a decided requirement. A draft can also retire an
answered question then. The question goes to `earlierQuestions`, its answer stays in `answers.json`, and `questions.md`
shows both.

A damaged file is reported with its path and never overwritten. The same goes for `spec.json` and `answers.json` with a
`version` that is higher than the one that this Prybar writes.
