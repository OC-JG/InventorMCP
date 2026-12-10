# Inventor MCP

An [MCP](https://modelcontextprotocol.io) server that turns a description of a part
into a **parametric** Autodesk Inventor model — one whose dimensions are driven by
named parameters and expressions, so that "make it 20 mm wider" is a parameter edit
rather than a rebuild.

```
"A 120 × 80 × 8 mm aluminium mounting plate, 10 mm corner radii,
 four M6 clearance holes 12 mm in from each edge."
```

becomes a part with six named parameters, two sketches, and an extrude / fillet /
hole tree — with every dimension driven by an expression:

| Parameter | Expression | Drives |
|---|---|---|
| `plate_w` | `120 mm` | sketch width |
| `plate_d` | `80 mm` | sketch height |
| `thk` | `8 mm` | extrude distance |
| `hole_d` | `6.6 mm` | hole diameter |
| `edge_margin` | `12 mm` | — |
| `corner_r` | `10 mm` | fillet radius |

and the hole grid spaced at `plate_w - 2 * edge_margin`, so widening the plate moves
the holes with it.

---

## Install

The server runs on your own machine, next to Inventor. Inventor's automation API is
Windows-only, so **for real geometry this must be a Windows machine with Inventor
installed**; everything else (writing recipes, validating them, the test suite) runs
anywhere.

```powershell
git clone --recurse-submodules https://github.com/OC-JG/InventorMCP
cd InventorMCP
powershell -ExecutionPolicy Bypass -File scripts\install.ps1
```

The script makes the venv, installs the package, pulls the DFM analyser submodule
if the clone skipped it, checks for Node, and registers the server with Claude
Code when the `claude` CLI is on PATH — printing the command to run yourself when
it is not. Safe to re-run.

The [DFM analyser](https://github.com/OC-JG/DFM) rides along as the `dfm/`
submodule, pinned to the version this repository's tests ran against — one clone
is the whole tool, and the same checkout is the browser tool: open
`dfm\dfm-tool.html`. Node 18+ is the analyser's one dependency (no `npm
install`); without it, everything except the DFM tools still works and
`dfm_capabilities` says exactly what is missing.

By hand, the script's steps are:

```powershell
git submodule update --init dfm
py -m venv .venv
.venv\Scripts\activate
pip install -e ".[inventor,dev]"
claude mcp add inventor -- .venv\Scripts\python.exe -m inventor_mcp
```

## Add it to Claude

### Claude Code

From inside the cloned repo, with the virtualenv active:

```bash
claude mcp add inventor -- python -m inventor_mcp --backend auto
```

The repo also ships a project-scoped [`.mcp.json`](.mcp.json), so if you open this
directory with Claude Code it will offer to enable the server for you. Check it with:

```bash
claude mcp list
```

That config runs [`scripts/serve.py`](scripts/serve.py) rather than
`python -m inventor_mcp` directly. The launcher needs only a Python — any Python —
and re-executes the server on the first interpreter that can actually import it,
preferring the repo's own `.venv`. It is there because the config file cannot know
which `python` a client will find, and the bare one is usually the wrong one; see
[When the connection fails](#when-the-connection-fails).

### Claude Desktop

Edit the config file — create it if it does not exist:

| OS | Path |
|---|---|
| Windows | `%APPDATA%\Claude\claude_desktop_config.json` |
| macOS | `~/Library/Application Support/Claude/claude_desktop_config.json` |

```json
{
  "mcpServers": {
    "inventor": {
      "command": "C:\\path\\to\\InventorMCP\\.venv\\Scripts\\python.exe",
      "args": ["-m", "inventor_mcp", "--backend", "auto"]
    }
  }
}
```

Restart Claude Desktop, then look for the tools icon in the message box.

> **Use the absolute path to the `python.exe` inside your virtualenv.** Claude
> Desktop launches the server without your shell's `PATH`, so a bare `"python"` is
> the single most common reason a server shows as failed. On Windows, note the
> doubled backslashes — JSON requires them.

### Any other MCP client

The server speaks stdio by default:

```bash
inventor-mcp --backend auto            # stdio
inventor-mcp --transport streamable-http
```

`--backend` takes `auto` (Inventor when available, otherwise the simulator),
`inventor` (fail loudly if Inventor is unreachable) or `mock` (always simulate).
Every flag has an environment variable too: `INVENTOR_MCP_BACKEND`,
`INVENTOR_MCP_TRANSPORT`, `INVENTOR_MCP_LOG_LEVEL`.

### The escape hatch

Inventor's API is much larger than the recipe schema — sheet metal, iLogic,
drawing views, assemblies. If you need one of those, you can hand the model the
API directly:

```powershell
set INVENTOR_MCP_ESCAPE_HATCH=on
```

That registers one extra tool, `run_inventor_script`, which executes Python
against the live application. **There is no sandbox.** It runs in the server's
own process with the same rights as whoever started it, so it can do anything
you can do at that keyboard. Every call is logged with the code it ran, and a
script that raises is rolled back by default — but that is containment of
mistakes, not of intent.

Without the variable the tool is not registered at all, so the model cannot see
that it exists, and no prompt can talk it into using something that is not
there. That is the intended state for anything unattended.

### Check it worked

Ask Claude to call `connect`. A healthy live connection replies:

```json
{"backend": "inventor", "simulated": false, "connected": true, "version": "2025"}
```

If it says `"backend": "mock"`, Inventor was not reachable and you are talking to the
simulator — useful, but it will not produce a real part. Run with
`--backend inventor` to see why it failed rather than falling back silently.

Then try: *"Model a 120 x 80 x 8 mm aluminium mounting plate with 10 mm corner radii
and four M6 clearance holes 12 mm in from each edge."*

### Which Claude can drive Inventor

Inventor is Windows software driven over COM, so **the server has to run on the
machine that has Inventor.** That is not a configuration detail — a client
running anywhere else cannot reach a CAD seat from there, whatever the config
says:

| How you use Claude | Can it drive Inventor? |
|---|---|
| Claude Code CLI on the Windows machine | Yes |
| Claude Code inside Claude Desktop, on the Windows machine | Yes — it reads this repo's `.mcp.json`, **not** `claude_desktop_config.json` |
| Claude Desktop's own MCP config, on the Windows machine | Yes — `%APPDATA%\Claude\claude_desktop_config.json`, which `install.ps1` writes |
| Claude Code on the web, or any container or cloud session | **No.** Linux, no Inventor, no COM. The simulator only |

A web session still validates recipes, runs the static checks and rehearses a
build against the simulator — useful, and it writes no CAD file. `--doctor` says
so in as many words when it is not on Windows, rather than reporting eight green
lines about a machine that cannot do the job. The `.claude/hooks/session-start.sh`
hook installs the package into a `.venv` so a web session at least has a server
that starts; `scripts/serve.py` then finds it without being told.

> **`.mcp.json` names a bare `"python"`, and it has to.** The file is shared and
> the interpreter is somewhere different on every machine, so it cannot carry an
> absolute path. That leaves the command resolved through `PATH` — and a
> GUI-launched client is handed the environment Windows gives GUI processes, not
> your shell's. On Windows the first `python` is often the WindowsApps execution
> alias, which resolves in a console and not reliably outside one. If the server
> starts by hand and not under your client, **that gap is the first thing to
> suspect**: register it with the absolute path to `.venv\Scripts\python.exe`
> instead of relying on `.mcp.json`. `--doctor` warns about this even when the
> launch it can test succeeds, because it cannot test the launch that matters.

### When the connection fails

If the client reports `CONNECTION_CLOSED`, "Connection closed", or just shows the
server as failed, run:

```powershell
.venv\Scripts\python.exe -m inventor_mcp --doctor
```

```
[ ok ] python       3.11 at C:\...\InventorMCP\.venv\Scripts\python.exe
[FAIL] mcp sdk      not importable: No module named 'mcp'
[ ok ] pywin32      11.0.0; Inventor is reachable
[ -- ] server       not checked: mcp sdk missing
[warn] analyser     not found: the DFM tool is not where this could find it

The server will not start: mcp sdk
```

It walks the whole chain — interpreter, SDK, pydantic, pywin32, the backend
`auto` picks, whether the server assembles, Node, the DFM analyser, and the
command your client actually launches — and prints the repair for anything that
is not `ok`. It does not connect to Inventor, and it deliberately needs none of
the things it reports on, so it still runs on the install where the server does
not.

The last of those is the one to read first, because it is the only line that
answers for the client rather than for the interpreter you just typed a path to.
Every other check describes *this* Python; a client launches a different command,
out of a config file, with no shell and no virtualenv. The `clients` line finds
those configs — `%APPDATA%\Claude\claude_desktop_config.json` and this repo's
`.mcp.json` — runs what each one says, and then **speaks MCP to it**: an
`initialize` request over stdio, exactly as a client would. Starting is not
serving, and a server that starts and then fails or hangs on the handshake looks
identical from the outside. So the line tells them apart — crashed (quoting the
stderr your client throws away), hung, answering with something that is not
JSON-RPC (a stray `print` on stdout will do it), or serving, with the protocol
version the two ends agreed. Eight green lines above a red `clients` line means
the package is fine and the wiring is not.

Almost every case is one of three:

| What the doctor says | What happened |
|---|---|
| `mcp sdk` / `pydantic` not importable | The client launched a Python the package is not installed into. Register the server by the **absolute path** to `.venv\Scripts\python.exe`, or use the shipped `.mcp.json`, which finds it for you. |
| `pywin32` not importable | The server starts but offers only the simulator, so `connect` cannot reach Inventor. `pip install -e ".[inventor]"` |
| `analyser` not found | The DFM tools have no analyser to call. `git submodule update --init dfm` |

A closed connection is not a crash you can read: an MCP server that raises before
it answers `initialize` has written its traceback to a stderr the client discards,
which is why every cause looks identical from the outside. The doctor is that
traceback, printed where you can see it.

If every line comes back `ok` and `connect` still fails, the server is not the
problem — the COM connection to Inventor is. Start Inventor, then add `--connect`:

```powershell
.venv\Scripts\python.exe -m inventor_mcp --doctor --connect
```

That attaches to the session already open — `GetActiveObject`, never `Dispatch`,
so it cannot launch Inventor or take a licence — and separates the three reasons
the attach fails, which `connect` alone reports identically:

| What it says | What happened |
|---|---|
| `Inventor.Application` is not registered | Inventor's COM registration is gone. Repair the install from Autodesk Access, or run Inventor once as administrator so it re-registers. |
| access denied | The two processes are at **different Windows integrity levels** — one is elevated and the other is not, and the running-object table is per level. Run Inventor and whatever launches the server the same way; neither elevated is the better answer. |
| no running Inventor session | Inventor is closed, or open where this process cannot see it: another Windows user, another remote-desktop session, or the elevation split above. |

The elevation mismatch is the one that fits "it worked yesterday": nothing about
the install has to change for it to start happening — launching Inventor as
administrator once is enough.

---

## How it works

The server does not ask a language model to write Inventor API calls. It asks for a
**part recipe** — a JSON document describing parameters and operations — and replays
that against Inventor itself.

```
description  ──►  recipe (JSON)  ──►  validate  ──►  build  ──►  .ipt / STEP / STL
                       ▲                  │
                       └── fix findings ◄─┘
```

That indirection is what buys the useful properties:

- **It is checkable.** `validate_recipe` catches undefined parameters, unit errors,
  open profiles and dangling references *before* Inventor is involved, and needs no
  Inventor at all.
- **It is parametric.** Every size travels as an expression string that Inventor
  stores on the dimension, not as a number baked into geometry.
- **It is re-runnable.** The same recipe rebuilds the part, and a recipe is small
  enough to keep in version control next to the code that generated it.

### Recipe example

```json
{
  "name": "MountingPlate",
  "units": "mm",
  "parameters": [
    {"name": "plate_w", "value": 120},
    {"name": "plate_d", "value": 80},
    {"name": "thk", "value": 8},
    {"name": "hole_d", "value": 6.6, "comment": "M6 clearance"},
    {"name": "edge_margin", "value": 12},
    {"name": "corner_r", "value": 10}
  ],
  "operations": [
    {"op": "sketch", "name": "Body", "plane": "xy", "entities": [
      {"type": "rectangle", "center": [0, 0], "width": "plate_w", "height": "plate_d"}]},
    {"op": "extrude", "name": "Plate", "sketch": "Body", "distance": "thk"},
    {"op": "fillet", "edges": {"filter": "vertical"}, "radius": "corner_r"},
    {"op": "sketch", "name": "Holes", "plane": "xy", "entities": [
      {"type": "point_grid", "center": [0, 0], "columns": 2, "rows": 2,
       "x_spacing": "plate_w - 2 * edge_margin",
       "y_spacing": "plate_d - 2 * edge_margin"}]},
    {"op": "hole", "sketch": "Holes", "diameter": "hole_d", "through_all": true}
  ]
}
```

Eleven more in [`examples/`](examples/), named so you can go and open one:
`mounting_plate` is the plate above, `angle_bracket` a mirrored L-section,
`flanged_shaft` a revolve with a bolt circle, `hex_standoff` a tapped polygon,
`enclosure_base` a shelled box, `cover_plate` a counterbored lid, `belt_pulley`
a revolved groove, `pipe_bend` a sweep along an arc, `duct_transition` a loft
from round to square, `threaded_boss` a tapped hole with a real thread, and
`moulded_housing` the part the manufacturability loop is demonstrated on.

Each one is exercised by the test suite -- it must parse, pass the static
checks, build, and leave a solid body, with every declared parameter reaching
the model -- so they cannot drift out of date.

### Sketches come out constrained

A `rectangle` is not four loose lines. It expands to four lines, six coincident
constraints, two horizontals, two verticals, a construction diagonal whose midpoint
pins the centre, and two driving dimensions carrying your expressions. A `polygon`
gets a construction circle, vertices coincident with it and equal-length edges —
leaving exactly one degree of freedom, its rotation. A `slot` gets four tangencies
and equal end radii.

This matters: an under-constrained sketch moves unpredictably when a parameter
changes, which is precisely the thing a parametric model exists to avoid. Sketches
are reported with a `fully_constrained` flag and `inspect_part` warns about the ones
that are not.

### Selecting edges and faces

Fillets and chamfers need to name topology, and topology has no stable names. Rather
than guessing indices, selectors describe intent:

```json
{"kind": "edge", "feature": "Extrusion1", "filter": "vertical", "limit": 4}
{"kind": "face", "filter": "top"}
{"kind": "edge", "filter": "circular", "near": [0, 0, 25], "within": 5}
```

`select_topology` previews what a selector matches — handles, sizes, positions —
before it is committed to a feature. Handles are valid only until the next rebuild,
and the server says so on every response that contains them.

---

## Working without Inventor

The server ships a second backend that simulates a session in memory. It is not a
geometry kernel — bodies are a bounding box plus a volume estimate, and topology is
synthesised from the sketch loops that produced it — but it is enough to:

- author and validate a recipe end to end,
- check that profiles close and that a selector will match the four edges you meant,
- see approximate mass, volume and bounding box,
- run the whole test suite on any OS.

Everything it returns is flagged `"simulated": true`, exports report
`"written": false`, and a parameter change reports that geometry was *not* re-solved.
It will not quietly pretend to be Inventor.

```bash
inventor-mcp --backend mock
```

---

## Manufacturability

If you have the [OnlyCat DFM tool](https://github.com/OC-JG/DFM) checked out,
this server can measure how manufacturable a part is by injection moulding,
enact the parts of that verdict which really are parameter changes, rebuild, and
ask the tool again.

```
improve_for_manufacture(path="bracket.ipt", rounds=3)
```

Hand it a part and it works on the next version of the file — `bracket_v2.ipt` —
so the original is untouched and the two can be compared. A STEP file is
imported and measured; it carries geometry and not the history that made it, so
there is nothing to drive and it says so rather than running a loop with nothing
to do. An `.stl` is analysed without starting Inventor at all.

Which parameter is the wall comes from the part where nobody has said: a shell
feature takes its thickness from somewhere, and whatever that expression reads
*is* the wall. That is a measurement, and it is reported with what it was read
from. A parameter that merely *looks* like the wall is offered and never
applied.

Each round reports which findings actually cleared, because a change that was
applied is not the same as a finding that was answered. Ratio fixes come out as
expressions — a rib becomes `wall_t * 0.45`, not `0.9 mm` — so the relationship
survives the next wall change instead of quietly re-breaking the check.

Dimensions the design depends on can be declared as key geometry and are then
refused, including anything a protected value is computed from:

```jsonc
{ "name": "seal_face", "value": "plate_t - gasket_crush", "frozen": true }
```

That protects `plate_t` as well — editing it would move the sealing face just as
surely, and it would not have appeared in any frozen list.

Findings no parameter answers — an undercut, a sink, a corner radius a mesh
cannot even be measured for — come back with the tool's own wording and a reason
for not touching them.

See [docs/DFM.md](docs/DFM.md).

---

## Tools

| Tool | What it is for |
|---|---|
| `connect` | Attach to Inventor, or to the simulator |
| `session_status` | Backend, open documents, active part and what it contains |
| `new_part` / `open_part` / `save_part` / `close_part` / `activate_part` | Document lifecycle; `open_part` takes an .ipt, a STEP/IGES/SAT file, or the next version of one |
| `part_recipe_schema` | Full JSON Schema plus the quick reference |
| `validate_recipe` | Static checks; no Inventor needed |
| `drawing_reading_schema` | The shape of a drawing reading, and how to record one |
| `drawing_recipe_schema` | The shape of a drawing recipe -- a drawing *of* a part |
| `rehearse_drawing_recipe` | What a drawing would say, held against the part it draws |
| `build_drawing_from_recipe` | Place the views, retrieve the dimensions, read the sheet back and check it |
| `check_against_drawing` | Compare a recipe against what a drawing says, dimension by dimension |
| `build_part_from_recipe` | The main text-to-model entry point |
| `apply_operations` | Append operations to an open part |
| `set_parameters` | Change driving dimensions and rebuild |
| `edit_feature` | Suppress, unsuppress, rename, delete |
| `rebuild_part` | Force a rebuild and report failures |
| `inspect_part` | Parameters, sketches, feature tree, size |
| `select_topology` | Preview what a selector matches |
| `measure_part` | Bounding box, volume, area, mass, centre of mass |
| `export_model` | STEP, STL, IGES, SAT, DWG, DXF, OBJ, 3MF |
| `capture_view` | Render a PNG |
| `check_manufacture` | Measure manufacturability, and say what would change |
| `improve_for_manufacture` | Change it, rebuild, measure again — a closed loop |
| `discover_dfm_roles` | Work out which parameter means what, from the part itself |
| `promote_parameters` | Name a parameterless part's dimensions in place, so the loop can drive it |
| `declare_dfm` | Say which parameter means what, and remember it in the part |
| `read_dfm_report` | Read a report exported from the DFM tool in a browser |
| `protect_geometry` | Declare key geometry that must not be changed |
| `compare_manufacture` | What moved between two runs — the question a versioned part answers |
| `dfm_capabilities` | The roles, the formats, and what needs a person |

Two prompts are published as well: `model_this_part` and `revise_part`.

Errors come back as data, not exceptions:

```json
{
  "ok": false,
  "error": "expression_error",
  "message": "Unknown parameter 'thicknes'.",
  "hint": "Declare it with `set_parameter` first. Known parameters: plate_w, plate_d, thk."
}
```

---

## Expressions

Values may be numbers (in the recipe's units) or expressions:

```
"plate_w / 2"        "1.5 in"        "wall * 2 + 3 mm"      "sqrt(2) * bolt_pcd / 2"
"sin(30 deg) * r"    "max(t, 3 mm)"  "flange_d - 16"
```

The evaluator tracks dimensions, so `10 mm * 10 mm` is an area, `50 mm / 10 mm` is a
count, and `10 mm + 5 deg` is rejected with an explanation. A bare number added to a
dimensioned one takes the document's units — `flange_d - 16` means 16 mm in a
millimetre part — which is how Inventor reads it too.

Expressions are parsed from a restricted AST: no attribute access, no calls other
than a maths whitelist, no comprehensions, and a length cap.

Units: `mm cm m micron in ft mil` for length, `deg rad grad` for angle, `ul` for
unitless counts. Inventor's own database units (cm, radians) never leak into the
tool surface.

---

## Layout

```
inventor_mcp/
  schema.py        recipe models (pydantic) - the contract with the caller
  expressions.py   restricted-AST evaluator with dimensional algebra
  units.py         display units <-> Inventor database units
  resolve.py       a recipe value -> (expression string, evaluated number)
  geometry.py      entities -> primitives + constraints + driving dimensions
  plan.py          the backend-neutral sketch IR
  builder.py       replays a recipe against a backend
  checks.py        what can be said about a recipe without building it
  rehearsal.py     builds it in the simulator; compares a live build to that
  session.py       open documents and what the server remembers about them
  backend/
    base.py        the contract both backends satisfy
    com/           live Inventor over COM (Windows)
    mock/          in-memory simulator
  versioning.py    naming and making the next version of a part file
  dfm/             manufacturability: read a DFM report, act on it, refuse to
  tools/           the MCP tool surface
  server.py        assembly: tools, resources, prompts, CLI
```

See [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) for why it is split that way,
[docs/INVENTOR_SETUP.md](docs/INVENTOR_SETUP.md) for the Windows/COM specifics,
[docs/DFM.md](docs/DFM.md) for the manufacturability loop and how key geometry
is protected, [docs/DECISIONS.md](docs/DECISIONS.md) for the choices that
surprise people — why a failed build is left where it stopped, why the
simulator counts as a real implementation, and why an honest "unknown" beats a
heuristic — and [docs/ROADMAP.md](docs/ROADMAP.md) for what comes next, in
what order, and why it is not a rebuild.

## Development

```bash
pip install -e ".[dev]"     # add ,inventor on the Windows machine, for pywin32
pytest                      # the whole suite, no Inventor required
```

### Status

The recipe layer, expression evaluator, geometry expansion, selectors, tool surface
and simulator are covered by the test suite and run on any platform.

**The first five examples build end to end against Inventor 2027.1**, and every
volume matches a hand calculation to five significant figures or better. Between them
they cover parameters with expressions, constrained sketches on all three origin
planes and on an offset work plane, extrudes and cuts, revolved-free profiles
from polylines and slots and bolt circles, blind and through holes, fillets and
chamfers chosen by selector, mirroring, shells, mass properties, and export to
STEP, STL and PNG.

Not yet exercised live: revolve, sweep, loft, patterns, threads and the
counterbore, countersink and tapped hole styles. Recipes now reach all of them —
`belt_pulley`, `pipe_bend`, `duct_transition`, `threaded_boss` and
`cover_plate` — so what is missing is a run, not a recipe. See
[docs/INVENTOR_SETUP.md](docs/INVENTOR_SETUP.md) for what is confirmed, what is
not, and the Inventor API quirks that cost the most time getting there.

## Inventor versions

Driven against **Inventor 2027.1** on Windows with Python 3.14 and pywin32, where
every quirk recorded in [docs/INVENTOR_SETUP.md](docs/INVENTOR_SETUP.md) was
measured, and reproduced on **Inventor 2026.1**, where a full acceptance run
passed every check it compared. Forty-seven of fifty-one enum values matched
2026.1's own type library; the four that did not are absent from it under those
names, so there is nothing to read rather than something to disagree with. See
["Inventor 2026"](docs/DEMO.md#inventor-2026).

Nothing older has been run. Earlier versions are likely to need different enum values, and the COM backend
reads them from Inventor's own type library first, so a machine with a working
pywin32 cache should be fine. The fallback table is *not* verified — where its
value is disputed the server now refuses rather than guessing, and
`scripts/dump_constants.py` prints what Inventor actually says. Reports from
2022–2025 are welcome and are the fastest way to widen this.

## Licence

MIT — see [LICENSE](LICENSE).

## Snap Fit XL add-in

[`addin/SnapFit/`](addin/SnapFit/) is a separate, native Inventor add-in (C#, no
MCP involved): a ribbon button that adds a cantilever, U, L, loop, annular or
torsion snap fit to the open part and shows the strain and forces while you
size it, reading modulus and Poisson's ratio from the part's Inventor material.
Each snap fit is driven by its own user parameters (`Snap1_Length`, ...) and
hangs off the face and edge it was placed on, so it can be edited in fx and
follows the part.
It needs the .NET 10 SDK to build; `addin\SnapFit\install.ps1` builds it and
registers it with Inventor 2027. `dotnet run --project addin/SnapFit/check`
checks the maths with no Inventor, and `--project addin/SnapFit/live` builds
every joint in a running one.
