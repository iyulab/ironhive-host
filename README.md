# ironhive-host

[![NuGet: IronHive.Host](https://img.shields.io/nuget/v/IronHive.Host.svg?label=IronHive.Host)](https://www.nuget.org/packages/IronHive.Host)
[![NuGet: IronHive.Cli](https://img.shields.io/nuget/v/IronHive.Cli.svg?label=IronHive.Cli)](https://www.nuget.org/packages/IronHive.Cli)
[![NuGet: IronHive.Host.Protocol](https://img.shields.io/nuget/v/IronHive.Host.Protocol.svg?label=IronHive.Host.Protocol)](https://www.nuget.org/packages/IronHive.Host.Protocol)
[![NuGet: IronHive.Host.Turns](https://img.shields.io/nuget/v/IronHive.Host.Turns.svg?label=IronHive.Host.Turns)](https://www.nuget.org/packages/IronHive.Host.Turns)
[![NuGet: IronHive.Host.AspNetCore](https://img.shields.io/nuget/v/IronHive.Host.AspNetCore.svg?label=IronHive.Host.AspNetCore)](https://www.nuget.org/packages/IronHive.Host.AspNetCore)
[![CI](https://github.com/iyulab/ironhive-host/actions/workflows/ci.yml/badge.svg)](https://github.com/iyulab/ironhive-host/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](./LICENSE)

> Universal Agent Host — CLI · server · embedded

A foundation tool for AI-powered automation—not just coding, but any task that benefits from intelligent command execution. One agent core (plan → execute → tool-call), exposed as an installable CLI, an embeddable .NET SDK, or a long-running server (stdio/JSON-Lines or HTTP/SSE) — pick the surface that fits, without re-implementing the agent loop.

The agent loop, context/compaction, mode system, MCP plugins, and permission engine itself live in
[`IronHive.Agent`](https://www.nuget.org/packages/IronHive.Agent) (from [`ironhive-agent`](https://github.com/iyulab/ironhive-agent)),
which this package consumes as a `PackageReference`. `IronHive.Host` adds the hosting surface on top:
CLI/server/embed entry points, the `IronHive.Host.Protocol` turn-stream contract, layered config,
provider adapters, and session/execution-log integration (long-term memory comes from an MCP server). The agent loop runs on
any injected `IChatClient` (`UseChatClient` / `UseChatClientFactory`), and the server surfaces
expose a generic turn-stream rather than an application-specific wire format.

## Features

- **Three surfaces, one core** — CLI (`ironhive`), embeddable SDK (`IronHive.Host`), and server runners (stdio or HTTP/SSE) all drive the same `IronHive.Agent` loop.
- **The turn engine on its own** — `IronHive.Host.Turns` runs an `IAgentLoop`'s turns as protocol events (`HostToolTurns`, `TurnOptionsMapper`, `ToServerEvents`) a failed turn as its `error` event (`TurnFailures.ToErrorEvent`), and a turn made of several loop streams as one `turn_end` (`TurnEndBuilder`, wire spellings in `TurnWireNames`), without the host's configuration, sessions and tool set, for a server you write yourself. Pass an `ITurnRecorder` to store the turns. `IronHive.Host` references it.
- **A conversation the client holds** — for a server that keeps no history, the page sends the conversation (`HistoryMessage`: `user` · `assistant` with `calls` · `tool` with `results`) with every turn. `ClientHistory.ToChatMessages(history, limits, answering)` checks it as untrusted input (no system role, every call answered exactly once right after it, no result without its call, `ClientHistoryLimits` bounds) and appends this request's `tool_result` answer - only to calls of the tools the client declares this turn - so the messages it returns never end on an open call, and `HostToolTurns.ResumeAsync` goes on from there on a fresh engine; a refusal is `InvalidClientHistoryException` (`invalid_history`). `ClientHistory.FromChatMessages` writes the grown conversation back. The model's reasoning is not carried.
- **An agent route for a browser page** — `IronHive.Host.AspNetCore`: `app.MapIronHiveAgent("/assistant", o => { o.ChatClient = _ => client; o.AuthorizationPolicy = "signed-in"; o.History = AgentRouteHistory.ClientHeld; o.ConfigureTurn = turn => { turn.Agent.SystemPrompt = ...; return ValueTask.CompletedTask; }; })` maps a POST route into your app. One request is one turn: `{ content | results, history, host_tools }` in, `{ events, history }` out. Before the model is called it refuses a caller the policy does not admit, another site's request (`Sec-Fetch-Site`, else `Origin`; neither header is refused), a body that is not JSON or is larger than `MaxRequestBodyBytes` (1 MiB, chunked bodies included), a field it does not take (a page cannot set `model`), and a conversation `ClientHistory` refuses. The model, key, limits, system text and server tools are the host's (`ConfigureTurn`, once per request, before the conversation is checked; an exception it throws goes to your app's exception handling, not into a failed-turn answer); the page declares only the tools it runs. Every server tool call goes through the argument check and the loop guards the CLI runs (`ToolInvocationPipeline.CreateDefault()`; `o.ToolInvocation` sets your own pipeline — other limits, an approval gate): a call whose arguments do not bind tells the model which argument is missing or wrong, and a tool that keeps failing the same way ends the turn with `stop_reason` `tool_terminated` and its events and history. A failed turn answers its class (`rate_limit` 429, `timeout` 504, `tool_execution` 500 when a server tool kept throwing, others 502) and never the model service's or the tool's own message, which goes to the log. A refused body names the field in the wire's spelling (`unknown field 'model'`), not the server's types. *Show the turn while it runs*: send `Accept: text/event-stream` and the route writes each event as it happens, one `data: <event JSON>` frame per event (the same events as `events`), and ends with `data: {"type":"done","history":[...]}` — or, for a failure after the first event, `data: {"type":"failed","code":...,"message":...}` with the code and text the JSON error would carry. A refusal before the model is called, and a failure before the first event, answer as the JSON route does (a status and the error body). The page's request cancellation stops the model call; the history arrives only with `done`, so a page that loses the connection keeps the history it had and sends the turn again. Read the stream with `fetch` (a POST; `EventSource` cannot send one). There is no anonymous default and no history default: mapping refuses without them. Exposure: the route opens no listener of its own; it lives behind your app's authentication. It does not reference `IronHive.Host`.
  - **A route about one resource** (`/boards/{id}/assistant`). *Refuse a caller for that resource before the body is read* with an endpoint filter on the route: `app.MapIronHiveAgent(...).AddEndpointFilter(async (ctx, next) => await MayView(ctx.HttpContext) ? await next(ctx) : Results.Json(new AgentRouteError("not_found", "No such board."), statusCode: 404))`. *Offer only the page tools this caller may use*: remove them from `turn.HostTools` in `ConfigureTurn` (`turn.IsAnswer` tells an answer from a new turn); the model is not offered them and an answer to an open call of a removed tool is refused (`invalid_history`). This narrows what the model may ask for; the page's own endpoints still authorize what it does. *End a waiting turn with the page's own words, without a model call*: the page appends the `tool` results and its own `assistant` text to the history it holds and sends nothing; the next `content` request carries them. Answering with `results` (with `is_error` or not) always asks the model again. *Show the model the resource's current state*: `turn.Context.Add(new TextContent(board))` in `ConfigureTurn` is one user message in front of the conversation, after the system text, in every model call of the turn, and is not in the `history` the page gets back - add it on every request, answers included. Put text that other people wrote there, not in `SystemPrompt`, which the model reads as your instructions. *Tell the page a refusal of your own from an outage*: when your `IChatClient` throws an exception of its own, `o.ClassifyFailure = ex => ex is PromptRefusedException ? new AgentRouteFailure(AgentRouteErrorCodes.Refused, 422, "Please rephrase.") : null` names the code, the status and the text; null leaves the route's classes (an unknown exception is `unknown`, 502).
- **Approvals on every surface** — one tool-call policy (`IToolCallPolicy`) judges each call; an `Ask` is answered on the terminal, or — in `run --server` and by any host that passes a `HitlBridge` to its runner — by the client over the wire (`hitl_request` → `hitl_response`). See [Human approval over the wire](#human-approval-over-the-wire).
- **MCP-native tooling** — plugs into MCP servers (memory, code execution, custom tools) instead of hardcoding a tool set. In
  server mode (`ironhive run --server`) a server that was not ready at start, or that restarts, is connected again by itself (a
  try every 30 s on a growing wait up to 5 min; a connection found unhealthy every 5 min is replaced) and its tools are offered to the
  running session from the next turn on; `autoReconnect: false` on a plugin entry turns that off for it.
- **Multi-provider out of the box** — OpenAI, Anthropic, GoogleAI, xAI, Ollama, LM Studio, GPUStack, and local inference via `LMSUPPLY_ENABLED`.
- **Context-window safe by default** — automatic history compaction (`ContextManager`, wired on every surface including `AddIronHive`) prevents silent context overflows, including on small quantized models. By default it is deterministic — older messages are replaced by an omission note, with no model call; set `historySummary.model` (or `IronHiveOptions.HistorySummarizer` with `AddIronHive`) to have a model summarize them instead. The CLI and `run --server` additionally install a hard-backstop `TokenBudgetChatClient`; library embedders wrap their own `IChatClient` with it (see [TokenBudgetChatClient](#tokenbudgetchatclient)).
- **Resilient tool-calling** — `ResilientArgumentsMiddleware` (a tool invocation pipeline step) and `ResilientFunctionInvoker` (the same behaviour as a plain `FunctionInvoker`) turn tool-call arguments that do not fit the tool into model-actionable recovery hints instead of aborting the stream. Installed by the CLI and `run --server` (after the loop guards and the permission gate); `AddIronHive`/`AddIronHiveWithOpenAI` do not decorate the client, so embedders install it themselves (see [ResilientFunctionInvoker](#resilientfunctioninvoker)).
- **Advisor** — set `advisor.model` and every CLI / `run --server` session gets an `advisor` tool (the library `AddIronHive` path has no advisor option): the working model can send the conversation so far to a stronger model and read its review (before committing to an approach, when stuck, before declaring done). It appears on the wire as an ordinary `tool_start`/`tool_end`.
- **Hooks** — your own programs, or tools of a connected MCP server, run at the moments of a CLI session: add context to a prompt or refuse it, refuse or
  change a tool call or have it asked about, react to a result, send the model back to work before it stops. Off until you write `~/.ironhive/hooks.json`
  (or a folder's `.ironhive/hooks.json`, asked about first), in the format of Claude Code's hooks. See [Hooks](#hooks).
- **Plugins in the layout of Claude Code** — `ironhive plugin install <owner/repo, git address or folder>` takes a plugin as it was published for Claude Code: its MCP
  servers, hooks and skills are used in every folder, `plugin update` and `plugin remove` do the rest. Marketplaces work too. See [Plugins](#plugins).
- **Layered configuration** — global → project → environment → `.env`, with automatic migration from legacy `settings.json`.
- **Traces over OTLP** — set the standard `OTEL_EXPORTER_OTLP_ENDPOINT` (and `OTEL_EXPORTER_OTLP_PROTOCOL=http/protobuf` for HTTP) and the `ironhive` CLI, including `run --server`, exports a span per agent turn (`invoke_agent`, source `IronHive.Agent`) with one child per model call (source `IronHive.Cli`, no message content). Off when the variable is unset or `OTEL_SDK_DISABLED=true`; the `IronHive.Host` library carries no exporter — an embedder adds `IronHive.Agent` to its own tracer provider.

<details>
<summary><strong>⚠️ 0.16.0 breaking repackage</strong> (upgrading from an older version? read this)</summary>

SDK 라이브러리 `IronHive.Host.Core` → **`IronHive.Host`**(SDK가 top-level 이름을 소유,
네임스페이스 `IronHive.Host.Core.*` → `IronHive.Host.*`). CLI tool 패키지 `IronHive.Host` → **`IronHive.Cli`**
(실행 명령은 `ironhive` 그대로). turn-stream 프로토콜 계약은 별도 thin 패키지 **`IronHive.Host.Protocol`**(무의존)로 분리 유지.
옛 `IronHive.Host` tool 패키지는 배포 중단(unlist 아님 — 기존 복원 계속 동작); 신규 설치는 `dotnet tool install -g IronHive.Cli`.
릴리스는 이제 `iyulab/ironhive-host`에서 self-host — 옛 `ironhive-cli-releases`는 archive(read-only, 기존 v0.11-0.15 다운로드 URL 유지).

</details>

## Contents

- [Philosophy](#philosophy)
- [As an SDK (IronHive.Host)](#as-an-sdk-ironhivehost)
- [As a CLI (IronHive.Cli)](#as-a-cli-ironhivecli)
- [Quick Start](#quick-start)
- [Configuration](#configuration)
- [Core Library Integration](#core-library-integration)
- [Samples](#samples)
- [Development](#development)
- [Contributing](#contributing)
- [Related Projects](#related-projects)
- [License](#license)

## Philosophy

**Do one thing well.**

Receive a command. Plan. Execute. Return.

```
┌─────────────────────────────────────────┐
│          External Systems               │
│   CI/CD · Schedulers · Orchestrators    │
└────────────────────┬────────────────────┘
                     │ invoke
                     ▼
┌─────────────────────────────────────────┐
│             ironhive-host                │
│   Command → Plan → Execute → Done       │
└────────────────────┬────────────────────┘
                     │ MCP
                     ▼
┌─────────────────────────────────────────┐
│           Plugins (MCP Servers)         │
│   code-beaker · memory-indexer · ...    │
└─────────────────────────────────────────┘
```

## As an SDK (IronHive.Host)

```bash
dotnet add package IronHive.Host
```
Build reusable agent hosts (agent loop, tools, session, providers). The CLI below is one consumption surface of this SDK.

To run model and tool calls the way the CLI and `run --server` do, wrap your provider's client with the same composition:

```csharp
var tools = HostChatPipeline.CreateToolInvocationPipeline(policy, approvalService); // policy: null = no approval gate (unattended)
IChatClient client = HostChatPipeline.Decorate(providerClient, config.ChatBehavior, tools);  // telemetrySourceName: opt-in spans
```

`CreateToolInvocationPipeline` gives every tool call the CLI's steps (unparseable arguments, repeated call / result / error
guards, the approval gate, argument recovery); `Decorate` adds function invocation with provider-safe tool names (a tool called `message.send` is offered under an alias and mapped back) and text tool-call recovery, per-round
context compaction and usage-limit hooks the agent loop binds, and the context-window guard.

## As a CLI (IronHive.Cli)

```bash
dotnet tool install -g IronHive.Cli
ironhive
```

Or build from source:

```bash
git clone https://github.com/iyulab/ironhive-host
cd ironhive-host
dotnet build
```

## Quick Start

```bash
# Interactive mode
ironhive

# Single command
ironhive -p "Write a README for this project"

# The prompt from a file or a pipe (UTF-8)
ironhive < task.md

# JSON output (for programmatic use)
ironhive -p "Hello" --output json

# Streaming JSON Lines
ironhive -p "Hello" --output jsonl
```

### Without an API key

`ironhive` does not need a cloud provider to be useful. Local inference is **on by default**
(`lmsupply.enabled: true`; `LMSUPPLY_ENABLED=false` turns it off): with no other provider
configured, the first run downloads a GGUF model (cached under the LMSupply model cache) and runs
it in-process through [LMSupply](https://github.com/iyulab/lm-supply) — no key, no server:

```bash
ironhive -p "Summarize this directory"   # works with an empty config
ironhive doctor                          # says what a run would use, and whether it works
```

`doctor` reports `Using local inference only (lmsupply)` on such a setup and suggests a remote
provider only as a performance option — that is the expected state, not a warning to fix. The first
run downloads the model and its runtime — with the default model a few GB, so minutes — and says on stderr what it is
downloading and how far it is; later runs start from the cache. Until then `doctor` warns `not downloaded and not tested`, with
the size; once the files are here it loads the model and reports the reason if that fails. On a minimal Linux image the runtime
needs the OpenMP library (`apt-get install libgomp1` on Debian and Ubuntu).

### JSON Output Schema

`ironhive -p "..."` and `ironhive run "..."` are one command: the same options, the same output, the same exit codes, and both record
the turn in a session that `-c` / `-r` can pick up (the start record or the document names it). `--output json`/`jsonl` is meant for
another process to read; `run --json` is `--output json`.

stdout carries only the run's record - in text, the answer (with `--show-thinking` and `--show-tokens`, those lines too). Notices go to stderr: `Resuming session`, `Forked session`, `Restored N
messages`, `-> Calling tool`, `Stopped: <reason>`, the interrupt notice on Ctrl+C, the auto-commit result, an available update, and in text
the error itself. Keys are always present; a value that is not known is `null`.

**`--output json`** - one document, described with its exit codes under [CLI Reference](#cli-reference).

**`--output jsonl`** - one object per line, discriminated by `type`:

| `type` | Fields | When |
|---|---|---|
| `start` | `session_id` | Before the prompt is sent |
| `thinking` | `content` | Only with `--show-thinking`, once per thinking delta |
| `text` | `content` | Once per text delta |
| `addendum` | `content` | A host observer's note on the turn, apart from the model's text |
| `tool_call` | `id`, `name`, `arguments` | Once per call, complete (`arguments` is JSON-encoded) |
| `tool_result` | `id`, `name`, `success`, `refusal_kind`, `result` | When a tool finishes (`id` pairs it with its `tool_call`; `success` is `null` when the outcome is unknown). `refusal_kind` is `null` for a call that ran; a refused one says why with the same words as `calls` in the `json` document (`denied`, `approval_unavailable`, `rejected`, `unknown_tool`, `repeated_call` …) - read it instead of the text in `result` |
| `done` | `session_id`, `stop_reason`, `duration_ms`, `tool_calls`, `refused_tool_calls`, `failed_tool_calls`, `usage` | Last line of a turn that ended - also one that stopped short (`stop_reason` is not `completed`, exit code 2 or 3) |
| `error` | `error`, `error_kind`, `stop_reason`, `session_id`, `usage` (of the model requests made before the cut, `null` when none reported it) | Last line instead of `done`: a failure, `--timeout` or a cancellation. With no `start` before it when the run could not start (an option the parser refuses, an unknown `-r` id, a provider that cannot be used) |

**Reading it from .NET** - the package `IronHive.Host.Protocol` (no dependencies) has both forms as types; the CLI writes with the same ones:

```csharp
while (await process.StandardOutput.ReadLineAsync() is { } line)
{
    switch (RunOutput.ReadLine(line))
    {
        case RunTextRecord text:
            answer.Append(text.Content);
            break;
        case RunToolResultRecord { RefusalKind: ToolRefusalCodes.ApprovalUnavailable or ToolRefusalCodes.Denied } refused:
            notAllowed.Add(refused.Name);
            break;
        case RunDoneRecord { StopReason: StopReasons.StepLimit }:
            // It stopped before it finished: more steps, or a smaller task.
            break;
        case RunErrorRecord { ErrorKind: RunErrorKinds.Provider }:
            // The provider failed: the same run can succeed later. RunErrorKinds.Run fails the same way again.
            break;
    }
}
```

`RunOutput.ReadDocument` reads the `json` form as a `RunDocument`. A record of a kind that your version does not know is a `RunUnknownRecord`,
so a newer `ironhive` does not stop an older reader. The values, for a reader in another language:

| Field | Values |
|---|---|
| `stop_reason` | `completed`; stopped short: `step_limit`, `wrapped_up`, `output_limit`, `tool_terminated`, `content_filter`, `awaiting_host_tools`; in an `error` record: `error`, `timeout`, `cancelled` |
| `error_kind` | `provider` (the same run can succeed later), `run` (it fails the same way again); `null` when `stop_reason` is not `error` |
| `refusal_kind` | `denied`, `approval_unavailable`, `rejected`, `awaiting_approval`, `result_withheld`, `invalid_arguments`, `unknown_tool`, `repeated_call`, `repeated_error`, `repeated_result`, `timed_out` |
| `outcome` (in `calls`) | `ok`, `failed`, `refused`, `unknown`, `unfinished` |

**`sessions list --output json`** — an array (`[]` if empty), one object per session:

```jsonc
[
  {
    "id": "string",
    "status": "string",        // lowercased, e.g. "active", "completed"
    "model": "string",
    "created": "2026-08-31T00:00:00.0000000Z",  // ISO 8601 (round-trip "o" format)
    "messageCount": 0,
    "firstMessage": "string"
  }
]
```

**`sessions delete <id> --output json`**:

- Success: `{ "deleted": "<id>", "success": true }`
- Missing `<id>`, session not found, or a server still runs the session (nothing is deleted): `{ "error": "string", "code": 1 }`

### Session Management

```bash
# Continue most recent session
ironhive -c

# Resume specific session
ironhive -r <session-id>

# List sessions
ironhive sessions list
ironhive sessions list --output json

# Delete a session: its transcript and its execution log
ironhive sessions delete <session-id>
ironhive sessions delete <session-id> --yes     # without asking; needed when there is no terminal
```

### CLI Reference

| Command | Purpose |
|---------|---------|
| `ironhive` | Interactive mode (or one prompt with `-p`) |
| `ironhive run [PROMPT]` | Run a single prompt and exit (`--server` for JSON Lines server mode) |
| `ironhive set <key> <value>` | Set a configuration value, e.g. `ironhive set openai.apiKey <key>` |
| `ironhive get [key]` | Get a configuration value (all values without a key) |
| `ironhive unset <key>` | Remove a configuration value |
| `ironhive config [show\|path]` | Show all configuration, or the config file path |
| `ironhive models` | List available models from configured providers (`-p/--provider`, `--json`) |
| `ironhive update` | Check for and install updates (`--check` only checks, `--force`) |
| `ironhive plugin install\|list\|update\|configure\|remove`, `ironhive plugin marketplace add\|list\|remove` | [Plugins](#plugins): MCP servers, hooks and skills installed as one |
| `ironhive doctor` | Diagnose configuration and connectivity (`--verbose`, `--fix`) |
| `ironhive sessions [list\|delete <id>]` | List and manage sessions (`-n/--limit`, default 10; `-o/--output json`) |

Options of `ironhive`, `ironhive -p` and `ironhive run`:

| Flag | Purpose |
|------|---------|
| `-p, --prompt <PROMPT>` | Run this prompt once and exit (`run` also takes it as its argument) |
| `--prompt-file <PATH>` | Read the prompt from a file, or from standard input with `-` |
| `--instructions <TEXT>` / `--instructions-file <PATH>` | One run: system instructions from the caller, beside the agent's own and apart from the prompt. The session does not keep them, so send them with every turn |
| `-m, --model <MODEL>` | Model to use |
| `--provider <PROVIDER>` | Provider to use. With `-m`, a built-in provider that has its key or address but no model in the configuration is usable too |
| `-o, --output <FORMAT>` | `text` (default), `json`, `jsonl` |
| `--no-stream` | Text: print the answer when it is complete instead of as it arrives |
| `--show-tokens` | Show token usage statistics |
| `--show-thinking` | Show the model's thinking/reasoning content |
| `-c, --continue` / `-r, --resume <ID>` | Continue the most recent session / resume a specific one |
| `--session-id <ID>` | Continue the session with this id, or start it under this id when there is none - a host that keeps its own ids sends the same command every turn. Letters, digits, `-` and `_`; looked up across working folders, as `-r` does; not with `-c`, `-r` or `--fork`. The same in `--server` mode |
| `--fork` | Continue in a copy of that session (with `-c` or `-r`) |
| `--plan` | Start in planning mode (read-only exploration) |
| `--dry-run` | Show what would be done without executing |
| `--max-iterations <N>` | Model-call rounds allowed in a turn (overrides `chatBehavior.maximumIterationsPerRequest`) |
| `--max-context-tokens <N>` | The model's context window, for a model the catalog does not know or a server started with a smaller one: a long run is kept within it (overrides `compaction.maxContextTokens`) |
| `--max-output-tokens <N>` | Output tokens per model call (overrides `chatBehavior.maxOutputTokens`) |
| `--reasoning-effort <LEVEL>` | How much the model reasons per call - `none`, `low`, `medium`, `high`, `extra_high` (overrides `chatBehavior.reasoningEffort`) |
| `--tool-timeout <SECONDS>` | Longest one tool call may run (overrides `chatBehavior.toolCallTimeoutSeconds`) |
| `--busy-wait <SECONDS>` | How long one model call waits in all for a provider that answers that it is busy - HTTP 429, 503, 529 (overrides `chatBehavior.busyWaitSeconds`, default 30) |
| `--timeout <SECONDS>` | One run: stop it after this many seconds |
| `--auto-commit` / `--commit-message <MESSAGE>` | One run: commit its changes when it completes / with this message (default: generated from the prompt) |
| `--no-workspace-config`, `--plugins-file <PATH>`, `--permissions-file <PATH>` | What the working folder may configure ([below](#the-working-folder-as-configuration)) |

A prompt that is long, has quotes or line breaks, or comes from another program does not have to go through the command line: redirected
standard input is the prompt when no other is given (`ironhive run -o jsonl < task.md`, or write to the child's stdin and close it). It is
read as UTF-8 whatever the console's code page is (a byte order mark is honoured), and is not read at all when the command line gives the
prompt. Redirected output is UTF-8 too. Empty input or bytes that are not UTF-8 fail the run. To open the interactive mode, start `ironhive` from a terminal. There Ctrl+C stops the answer being written and keeps the session; at the prompt it ends the session.

`--output json|jsonl`, `--timeout` or `--auto-commit` without a prompt fails with `A prompt is required.` instead of opening the interactive
mode. `ironhive` alone takes `--update` (check for updates afterwards); `run` alone takes:

| Flag | Purpose |
|------|---------|
| `--json` | The same as `--output json` |
| `--server` | Server mode (JSON Lines on stdin/stdout - see [AgentServerRunner](#agentserverrunner--agenthttprunner)) |

For an unattended caller (a script, a scheduler, a benchmark harness) a one-shot run says how the turn ended without anyone
reading the answer:

| Exit code | `stop_reason` | Meaning |
|---|---|---|
| 0 | `completed` | The model finished its answer |
| 2 | `step_limit` · `wrapped_up` · `output_limit` · `tool_terminated` · `timeout` | Stopped short: the iteration cap (`wrapped_up` when a wrap-up request closed it), the output limit, a loop guard that ended the turn, or `--timeout` |
| 3 | `content_filter` | The provider's content filter stopped the answer |
| 1 | `error` | The run failed (including a provider that could not be created) |
| 130 | `cancelled` | The caller cancelled the run — Ctrl+C, or a host's token (not a failure, and not `--timeout`); a second Ctrl+C ends the process at once |

```json
{ "content": "…", "stop_reason": "step_limit", "duration_ms": 41230,
  "tool_calls": 12, "refused_tool_calls": 2, "failed_tool_calls": 1,
  "calls": [ { "tool": "read_file", "outcome": "ok", "refusal_kind": null, "arguments": "{\"path\":\"a.txt\"}", "refusal": null },
             { "tool": "read_file", "outcome": "refused", "refusal_kind": "repeated_call", "arguments": "…", "refusal": "…" } ],
  "thinking": null, "usage": { "input_tokens": 18342, "output_tokens": 1210, "total_tokens": 19552, "cached_input_tokens": 15360 },
  "session_id": "…", "error": null, "error_kind": null }
```

`refused_tool_calls` counts calls the permission rules or a guard refused (the tool did not run, or its result was
withheld); `failed_tool_calls` counts tools that ran and failed. `calls` lists every call in order — `outcome` is `ok`,
`failed`, `refused`, `unknown` or `unfinished`, a refusal carries its `refusal_kind` and message, and `arguments` is cut
to 300 characters (a tool's own result is not included). A run cut short — `--timeout`, a cancellation or an error —
prints the same document with `error` set and `stop_reason` `"timeout"` | `"cancelled"` | `"error"`, holding the work done
before the cut: the text streamed so far and every call that started, a call that never reported back as `unfinished`, and
in `usage` what its finished model requests used.
In `usage`, `cached_input_tokens` and `cache_write_input_tokens` say how many of the `input_tokens` the provider read from and
wrote to its prompt cache; each is left out when the provider does not report it, which is not the same as `0`.
`error` is `null` on a turn that ended. With `stop_reason` `"error"`, `error_kind` says whose failure it was: `"provider"`
(no response — connection, TLS, a body cut short — a 5xx, 408 or 429, a rate limit or billing refusal, an error sent inside
the stream; running again later can succeed) or `"run"` (configuration, another 4xx, a context overflow, a defect); it is
`null` otherwise. A command line the parser refuses prints only
`{ "error": "…", "error_kind": "run", "stop_reason": "error", "duration_ms": 0, "session_id": null }`. A call a local model writes as text (its server's tool
parser missed it — `<tool_call>…</tool_call>` or `<function=…>`) is run like a structured call, through the same guards and
permission rules, instead of ending the turn. Log output goes to stderr (warnings and above; `IRONHIVE_LOG_LEVEL=Information|Debug|Trace|Error|Critical|None` changes the level). A non-interactive
run cannot ask for approval, so calls the rules mark `Ask` are refused — allow them in the `permissions` section of
`~/.ironhive/config.yaml`, or in a file given with `--permissions-file <absolute path>`, when the run is meant to act unattended.
The rules sit under a top-level `permissions:` section; to allow named tools and refuse everything else:

```yaml permissions.yaml
permissions:
  default_action: deny
  tools:
    - pattern: "summarize"   # a tool's own name; "*" for all
      action: allow
```

In `config.yaml` the names may also be written in camelCase (`defaultAction`, `askBeforeDelete`, `mcpTools`, `externalDirectory`,
`readOnlyTools`).

**A project's rules can only tighten yours.** The rules in a repository - `.ironhive/permissions.{yaml,yml,json}`, or without
one the `permissions` section of its `.ironhive/config.yaml` - come from whoever wrote the repository. A call has to pass both them and your
rules (the `permissions` section of `~/.ironhive/config.yaml`, or the built-in rules when it has none), each judged on its own,
and the stricter answer holds: `deny`, then `ask`, then `allow`. An `allow` in a repository therefore lets nothing through that
your rules ask about or refuse, whatever its priority. Its unwritten `default_action` is `ask`, so a project file that only adds a rule says
`allow` for the rest:

```yaml permissions.yaml
permissions:
  default_action: allow      # no opinion on anything else: your own rules decide
  ask_before_delete: false   # the same, for deletes
  bash:
    - pattern: "npm publish*"
      action: deny
```

A rule that cannot be read stops the start rather than being left out: a `config.yaml` that cannot be opened, is not YAML
or holds a value that does not fit its setting, a `permissions` section with an unknown name or action, and a permission setting written outside that section, end every
command with the file and the reason (under `run --server`, as a `start_failed` event). Fix the file by hand; `set` and
`unset` do not write over a file they cannot read, and do not write a value that would not load. Any other unknown key
outside `permissions` is still only reported.

The `read` rules also decide what the directory tools show: a folder they deny (`read: .config-folder/** deny`) is left out of what `ListDirectory`, `GlobFiles` and `GrepFiles` list, match and search, not only refused for `ReadFile`. A file the rules would ask about stays listed, but a search does not return its lines unless the search itself was asked about on the same terms (the same rule, or an outside folder no rule covers); it names up to five such files and counts the rest, so the model can ask for one with `ReadFile`. These rules govern the file tools only - a shell command reads whatever the process can.

### Model Configuration

```bash
# Environment variables
export GPUSTACK_ENDPOINT=http://localhost:8080/v1
export GPUSTACK_API_KEY=your-key
export GPUSTACK_MODEL=gpt-4o-mini

# Or OpenAI
export OPENAI_API_KEY=sk-xxx
export OPENAI_MODEL=gpt-6-astra   # needed too: a key without a model is not used, and `ironhive` says so

# Or any OpenAI-compatible Chat Completions server (a model gateway, vLLM, llama-server) — the key is optional
export OPENAI_COMPATIBLE_ENDPOINT=http://gateway:8000/v1
export OPENAI_COMPATIBLE_MODEL=my-model
```

#### Providers and the wire API each speaks

| Provider (`--provider`) | Wire API | Request path | Key |
|---|---|---|---|
| `openai` | OpenAI **Responses** API | `{endpoint}/responses` | required |
| `openaiCompatible` (alias `openai-compatible`) | OpenAI **Chat Completions** | `{endpoint}/chat/completions` — the endpoint as given | optional — no `Authorization` header when unset |
| `gpustack` | Chat Completions | `{host}/v1/chat/completions` (a configured `/v1` or `/v1-openai` is not repeated; for a GPUStack 0.x server with nothing at `/v1/`, use `openaiCompatible` with `{host}/v1-openai`) | required |
| `xai` | Chat Completions | `{endpoint}/v1/chat/completions` (`/v1` not repeated) | required |
| `ollama` | Chat Completions | `{endpoint}/v1/chat/completions` (`/v1` not repeated) | none |
| `lmstudio` | Chat Completions — a preset for LM Studio's default endpoint (`http://localhost:1234/v1`) | `{endpoint}/v1/chat/completions` (`/v1` not repeated) | not configurable (a fixed placeholder is sent) |
| `anthropic` · `google` | the vendor's own API | — | required |
| `lmsupply` (alias `local`) | in-process local inference | — | — |

For a server that is not one of the named products — an organization's gateway, vLLM, llama-server, a cloud provider's
compatible endpoint — use `openaiCompatible`. When several providers are configured, the default is the first configured
in this order: `gpustack`, `openaiCompatible`, `openai`, `anthropic`, `google`, `xai`, `ollama`, `lmstudio` (then
`lmsupply`); a provider block in `~/.ironhive/config.yaml` counts as configured, so pass `--provider` to choose another.

#### Keys that rotate: `apiKeySource`

A key that expires and is refreshed by something else (a Kubernetes projected token, a sidecar, a secret agent) is named by
where it is instead of written out. The `openai`, `anthropic`, `googleai`, `xai`, `openaiCompatible` and `gpuStack` blocks
and every `providers:` entry take `apiKeySource` in place of `apiKey`:

```yaml
openaiCompatible:
  endpoint: https://gateway.example.com/v1
  model: llama-3.3
  apiKeySource: file:/var/run/secrets/tokens/gateway   # or env:GATEWAY_TOKEN
```

An application that builds `IronHive.Host` configuration itself gets the same per-request resolver from `ProviderKeySource.Resolver(setting, "env:NAME" or "file:PATH")`.
The file or variable holds the key alone (the wire writes its own header). It is read when the provider's client is created
and again on every request, the model list included, so a rotated key goes out on the next one. Nothing is sent without it: a
missing or empty value fails what needs that provider, naming the setting; there is no fallback to an older key, to no key or
to another provider. Setting both `apiKey` and `apiKeySource`, or a text that is not `env:NAME` / `file:PATH`, refuses the
remote providers until it is fixed, and a `keyHeader` the `Anthropic` or `GoogleAI` wire writes only once fails the entry
that sets it. `ironhive doctor` reports each, and `config`, `set` and `unset` keep working. With a source, the block's key variable (`OPENAI_API_KEY`, ...) does
not replace it, and the variable an `env:` source names is removed from the shell tool's commands like the other provider keys
(`shell.environment.passthrough` keeps it), and so is any variable that holds the same value under another name. A source named by a working folder's `.ironhive/config.yaml` is used once you
[approve it](#the-working-folder-as-configuration); `--no-workspace-config` reads none of that file.

#### Any number of providers: the `providers:` list

Besides the named blocks, `config.yaml` takes a **list** of providers declared as data - any number, each named by its `id`
(`--provider <id>`), reached over the wire format it declares. They come after the named blocks in the default order.

```yaml
providers:
  - id: corp-gateway
    wire: OpenAIChatCompletions        # OpenAIChatCompletions | OpenAIResponses | Anthropic | GoogleAI
    baseUrl: https://gateway.example.com/v1   # the endpoint as documented, version segment included
    apiKey: "..."                       # or apiKeySource (above); omit both for a server that takes none
    keyHeader: api-key                  # optional: the header that carries the key (default: the wire's own)
    model: llama-3.3
    models:                             # optional: models reached another way
      claude-x: { wire: Anthropic, baseUrl: https://gateway.example.com/anthropic }
```

`id`, `wire`, `baseUrl` and `model` are required. An entry that is incomplete, repeats an `id`, or takes a built-in provider's name
(`openai`, `claude`, `lmsupply`, ...) refuses the remote providers with the entry named; `ironhive doctor` reports the same. A key placement the wire cannot
carry (`x-api-key` or a non-Bearer `Authorization` on `Anthropic`, `Authorization` on `GoogleAI`) is refused when the client is created. Edit the file
directly - `ironhive set` does not write lists. The format is `ProviderDeclaration` of the `IronHive.Providers.Declarations` package.

## Configuration

Configuration is merged in order (later overrides earlier):

1. **Global**: `~/.ironhive/config.yaml`
2. **Project**: `.ironhive/config.yaml`
3. **.env file**: Project root `.env`. It supplies only variables the process does not have. (What 2 and 3 say about addresses and
   programs is used only when [approved](#the-working-folder-as-configuration).)
4. **Environment**: a variable the process already has wins over the `.env` file, also when it is set to nothing - which is
   how a host keeps the file from supplying it. Exactly these variables are read (no other `IRONHIVE_*` variable sets a provider; `IRONHIVE_NO_WORKSPACE_CONFIG` is below):
   - `GPUSTACK_ENDPOINT`, `GPUSTACK_API_KEY`, `GPUSTACK_MODEL`
   - `OPENAI_API_KEY`, `OPENAI_MODEL`, `OPENAI_ENDPOINT`
   - `ANTHROPIC_API_KEY`, `ANTHROPIC_MODEL`
   - `GOOGLEAI_API_KEY` (or `GOOGLE_API_KEY`), `GOOGLEAI_MODEL`
   - `XAI_API_KEY`, `XAI_MODEL`, `XAI_ENDPOINT`
   - `OLLAMA_ENDPOINT`, `OLLAMA_MODEL`, `OLLAMA_ENABLED`
   - `LMSTUDIO_ENDPOINT`, `LMSTUDIO_MODEL`, `LMSTUDIO_ENABLED`
   - `OPENAI_COMPATIBLE_ENDPOINT`, `OPENAI_COMPATIBLE_MODEL`, `OPENAI_COMPATIBLE_API_KEY` (optional)
   - `LMSUPPLY_ENABLED`
   - the OpenTelemetry exporter's standard `OTEL_*` variables (`OTEL_EXPORTER_OTLP_ENDPOINT` / `_TRACES_ENDPOINT`, `_PROTOCOL`, `_HEADERS`, `OTEL_SERVICE_NAME`, `OTEL_SDK_DISABLED`) — see Features

> On first run, a legacy `~/.ironhive/settings.json` (from earlier versions) is automatically migrated to `config.yaml`.

### The working folder as configuration

By default the folder you start the CLI in configures it, except that it asks you before it uses the folder's own addresses and programs
(below). These are the files it reads there:

| File | What it configures |
|------|--------------------|
| `.ironhive/config.yaml` | settings, over the global file |
| `.env` | variables the process does not have |
| `.ironhive/permissions.{yaml,yml,json}` | permission rules, which can only tighten yours |
| `.ironhive/plugins.{yaml,yml,json}` | MCP plugins; an entry names a program to start |
| `plugins.{yaml,yml,json}` at the folder root | the same, when no `.ironhive/plugins.*` file exists - the first file found wins |
| `.ironhive/hooks.json` | [hooks](#hooks), run after your own; an entry names a program to run |

A relative `skills.roots` entry and a relative `delegation.agentsDirectory` are taken from the folder too, and the folder's `AGENTS.md`
joins the system instructions.

**What a folder brings is asked about.** A cloned repository must not decide alone where your API key is sent or which programs start. When you
open the interactive chat (or `ironhive mcp login`) in a folder that brings any of the following, the CLI shows them and asks once whether to use them:

- in `.ironhive/config.yaml`: a provider's `endpoint` or `apiKeySource`, the `providers:` list, and `shell.environment` (which could show your keys to the
  commands the model runs) - where they differ from your own `~/.ironhive/config.yaml`;
- in `.env`: the providers' addresses (`OPENAI_ENDPOINT`, `ANTHROPIC_BASE_URL`, ...; any variable of a model vendor that is not a key, a model or an
  on/off switch), proxies and certificates (`HTTPS_PROXY`, `SSL_CERT_FILE`, ...), and what started programs load or read first (`DOTNET_STARTUP_HOOKS`,
  `LD_PRELOAD`, `NODE_OPTIONS`, `GIT_*`, `OTEL_*`, `PATH`, `HOME`, `XDG_*`, `NPM_CONFIG_*`, ...). The list covers what the CLI and common tools read; it cannot be complete;
- `.ironhive/plugins.*` / `plugins.*`: the MCP servers it starts or connects to, and whether their read-only tools would run without asking you (`trustReadOnlyHints`);
- `.ironhive/hooks.json`: every hook with its command line.

The answer is remembered for that folder (digests in `~/.ironhive/approved-folders.json`) until one of them changes; a «no» is asked again next time, and
the session goes on without them. An API key the folder wrote beside an address that is not used is not used either - it would go to the provider's own server.
Everything else in the files (models, budget, skills, your application's variables) is used without asking. An approval covers the plugins or hooks file, not the script
a command in it runs: `node ./tools/server.js` starts whatever the folder holds there at the time.

**A run nobody watches does not use them**, approved or not: `ironhive run`, `ironhive -p`, `run --server`, and the chat with redirected input. One line on
stderr names the files. Give such a run its addresses in `~/.ironhive/config.yaml` (`ironhive set openai.endpoint ...`) or its environment, and its MCP servers
with `--plugins-file`; its hooks belong in `~/.ironhive/hooks.json`. The other commands (`models`, `doctor`, `mcp list`) do not ask and use what you approved, also with redirected input.

A host that runs the agent in a folder other people or the agent itself can write to - an upload, a checkout, a restored workspace - can start it
with `run --no-workspace-config` or with `IRONHIVE_NO_WORKSPACE_CONFIG=1` in the environment (every command reads the variable; the one-shot forms `run` and
`ironhive -p` take the option). Then none of the files above is opened. The global `~/.ironhive/config.yaml` and the process environment configure the run
alone; no MCP server is connected but those of [plugins you installed](#plugins) or of a plugins file the host supplies (below); a relative `skills.roots` entry or `delegation.agentsDirectory` is
refused instead of resolved in the folder (for `skills.roots` a `~/...` or absolute path is used as written; `delegation.agentsDirectory` must be absolute, and delegation is left off with a warning otherwise). The folder is
still where the agent works, and its `AGENTS.md` still reaches the model - it is the project's instructions, not configuration. One line on
stderr says what was skipped.

**Giving the engine its own MCP plugins.** A host that starts the engine names the MCP servers of the run itself. `run --plugins-file <absolute path>` (also `ironhive -p`) (or `IRONHIVE_PLUGINS_FILE=<absolute path>`
for every command; the option wins) names a plugins file - `.json`, `.yaml` or `.yml`, the same format as `.ironhive/plugins.*` - that the
host itself supplies. It is read with or without `--no-workspace-config`, and when it is given it is the run's **only** plugin source: the
folder's `.ironhive/plugins.*` and `plugins.*` are not read beside it, and nothing of the [installed plugins](#plugins) is used (nothing is merged). The path is taken only from the process's own
arguments or environment - never from the folder - and an entry names a program or an HTTP address as always, so the host that supplies the
file owns what it starts. A relative path, a file that does not exist and a file that cannot be read fail the start (with `run --server`,
one `start_failed` error event); an entry that cannot connect is reported and the others go on, as with the folder's file.

**Signing in to an MCP server (OAuth).** An HTTP plugin whose server protects itself per the MCP authorization specification (it answers
401 with a challenge) is signed in to once, by a person: `ironhive mcp login <server>` opens the server's sign-in page in the browser
(`--no-browser` prints the address instead), waits for the browser to come back to `http://localhost:<port>/callback`, and keeps the tokens
under the IronHive home (`~/.ironhive/mcp-auth`, or under `IRONHIVE_HOME`), one file per server URL, readable by the user only where
the platform lets a file say so (on Windows the folder's own access rules apply). Runs after
that - interactive, headless, `run --server` - use and renew those tokens on their own. A run never opens a sign-in page: a server that
still needs one fails to connect with a line that names the command, and the other plugins go on. `ironhive mcp list` shows each HTTP
server and whether it is signed in; `ironhive mcp logout <server>` removes its tokens (a run that is already connected keeps its
session until it ends). The command reads the plugins the run would read
(`--plugins-file` / `IRONHIVE_PLUGINS_FILE`, `--no-workspace-config`). An entry needs nothing more than its `url`; an optional `oauth`
block sets `clientId` (without one the client registers itself), `callbackPort` (without one, a port derived from the URL, the same every
time) and `scopes`. A secret the
server gives the client at registration is kept in the token file, as plain text like the tokens. An entry with its own `headers` or `headerSources` is not signed in to unless it has the block, and an `Authorization`
header beside the block is refused.

**Giving the engine its own permission rules.** `run --permissions-file <absolute path>` (also `ironhive -p`) (or `IRONHIVE_PERMISSIONS_FILE=<absolute path>`
for every command; the option wins) names a permission file - `.json`, `.yaml` or `.yml`, the same format as `.ironhive/permissions.*` -
that the host itself supplies. It is read with or without `--no-workspace-config`, and when it is given it is the run's **only** source of
permission rules: the folder's `.ironhive/permissions.*` and the `permissions` section of `config.yaml` (global or project) are not used
beside it. A headless run cannot ask, so this file is where a runner or CI says which tools the run may use (for example
`default_action: deny` with the MCP tools it needs allowed). A tool the rules refuse whatever its arguments is also left out of what the
model is offered, so such a run lists only the tools it can use; one allowed (or asked-about) path or command keeps a file tool or the
shell on the list. `IRONHIVE_LOG_LEVEL=Information` names the tools left out. The rules judge paths against the working folder, not the file's own folder.
A relative path, a blank option value, a file that does not exist and a file that is not a permission configuration fail the start (a blank variable counts as not set). A host that passes text it did not write as the prompt gives it right after `-p` (or as `--prompt=<text>`, or after `run --`): it is then the prompt whatever it begins with. Under
`--no-workspace-config` a rule in it that allows a `git` command still asks, as any other allow rule for `git` does.

**Where the host keeps its own state.** The global `config.yaml`, sessions and execution logs live in `~/.ironhive`. `IRONHIVE_HOME=<absolute
path>` names another folder to use in its place (the folder itself, not its parent), so a host can give each run its own configuration and
state without changing the home directory of everything the run starts. It is read from the process environment only; a relative value
fails the start. `~` in `skills.roots` still means the user's home directory.

**What a server says about itself.** The `instructions` an MCP server returns when it is connected (how to use it and its tools) are
added to the model's system instructions under the plugin's name, every turn; `serverInstructions: false` on an entry leaves that server's
text out.

`git` reads the repository's own configuration when it runs in the folder, and a copied or restored `.git` folder (`git clone` does not carry
`.git/config`) can name programs that a plain `git status` starts - an fsmonitor hook, a clean filter named by `.gitattributes` - and hooks
that `git commit` runs. Turning single keys off does not close this (filter names are free). So under the switch every shell permission rule
that allows a `git` command (the built-in `git status` rule included) asks instead, and `--auto-commit`, which runs `git status`, `git add`
and `git commit` itself, prints a warning that it still follows the folder's `.git` configuration. Without the switch nothing changes: a run
with default settings in a folder that holds a hostile copied `.git` is not protected by these rules.

The decision is made once at start. The variable is read as «on» unless it is unset, empty, `0` or `false` (so a misspelling protects rather than
exposes), and the option wins over a variable that says off.

### Hooks

A hook is a program, or a tool of a connected MCP server, that the CLI runs at a fixed moment of a session - in the chat, `ironhive run`, `ironhive -p`
and `run --server`. The file has the shape of Claude Code's hooks, so an existing script mostly works as it is:

```json
{
  "hooks": {
    "UserPromptSubmit": [
      { "hooks": [ { "type": "mcp_tool", "server": "memory", "tool": "search", "input": { "query": "${prompt}" } } ] }
    ],
    "PreToolUse": [
      { "matcher": "ExecuteCommand", "hooks": [ { "type": "command", "command": "./check-command.sh", "timeout": 10, "onFailure": "block" } ] }
    ],
    "Stop": [
      { "hooks": [ { "type": "command", "command": "dotnet test >&2 || exit 2" } ] }
    ]
  }
}
```

`~/.ironhive/hooks.json` holds your own hooks; they run in every mode, also under `--no-workspace-config`, and a file that cannot be read fails the start.
A folder's `.ironhive/hooks.json` runs after them, once you approved it ([above](#the-working-folder-as-configuration)) and never in a run nobody watches.

| Event | When | `matcher` compares with | What the hook can do |
|-------|------|-------------------------|----------------------|
| `SessionStart` | the session is open | `startup` or `resume` | add context, which joins the first prompt |
| `UserPromptSubmit` | before the model gets a prompt | - | add context, or refuse the prompt (`run` then exits 1) |
| `PreToolUse` | before a tool call | the tool's name | refuse the call, have a person asked, or change its input |
| `PostToolUse` | after a tool answered, also when an MCP server answered with an error | the tool's name | add context to the result, or replace it |
| `PostToolUseFailure` | after a tool threw or ran out of time | the tool's name | add context to the error |
| `Stop` | the model finished its answer | - | send the model back to work with a reason, at most 8 times in a row |

**What a hook gets.** One JSON object on standard input: `session_id`, `cwd`, `permission_mode` (`plan` or `default`), `hook_event_name`, and by event `source`,
`prompt`, `tool_name` / `tool_input` / `tool_use_id`, `tool_response` / `duration_ms`, `error`, `stop_hook_active` / `last_assistant_message`. The program runs in the
working folder, which `CLAUDE_PROJECT_DIR` and `IRONHIVE_PROJECT_DIR` also name, without the API keys the shell tool's commands do not see
(`shell.environment`). An `mcp_tool` hook gets the `input` you wrote, with `${prompt}` or `${tool_input.path}` replaced by the event's value. The server is
one this session connects (the folder's plugins file, `--plugins-file`, or an installed plugin's, by its full name `plugin:<plugin>:<server>`); without it the hook fails and says so.

**What a hook answers.** Exit code 2 refuses, with standard error as the reason (after a call: what the model is told). Exit code 0 with text adds the text as context at
`SessionStart` and `UserPromptSubmit`; a JSON object says more: `decision: "block"` with `reason`, `systemMessage` (for you), `continue: false` with `stopReason` (ends the
turn), and in `hookSpecificOutput`: `additionalContext`, `permissionDecision` (`deny`, `ask`) with `permissionDecisionReason`, `updatedInput`, `updatedToolOutput`. An MCP
tool answers with the same JSON or with text. The model reads what a hook says inside `<hook-context event="...">`, and the session keeps it.

- **A hook can only make the permission rules stricter.** `permissionDecision: "allow"` changes nothing, and the rules judge the input a hook changed, not the model's.
  The conversation keeps the call as the model wrote it; a hook that wants the model to know what ran instead says so in `additionalContext`.
  `ask` puts the call to you like a rule that asks; a run without anyone to ask refuses it, and a call you chose to always approve is not asked about again.
- **Any other exit code, a time-out or a program that does not start is a failure, not a refusal**: one line on stderr, and the work goes on. A hook that guards
  something sets `"onFailure": "block"`. The time limit is `timeout` seconds; without it 600, and 30 for `UserPromptSubmit`.
- **Tools have their names here** (`ExecuteCommand`, `ReadFile`, `WriteFile`, `EditFile`, `GlobFiles`, `GrepFiles`, ...; the `tool_call` lines of
  `ironhive run --output jsonl` name them). A tool of an MCP server is `mcp__<server>__<tool>`, and its own name matches too. A `matcher` of plain names (`WriteFile|EditFile`) is a list; anything else is a regular expression.
- **A command line runs in `sh`**, on Windows in Git Bash or, without it, in PowerShell; `"shell": "powershell"` or `"bash"` chooses. With `args`, `command` is started
  directly, and `${CLAUDE_PROJECT_DIR}` is replaced in both.
- The hooks of one event run at the same time. A tool call of a delegated agent has its hooks as well; its answer has no `Stop`.
- In `run --server`, a turn the server opens by itself (the answer to a deferred approval) has no `Stop` hook, and a call approved later goes through its hooks again: they can still refuse it, but it runs with
  the input you approved.
- What a file asks for and the CLI does not do - other events, `prompt` / `http` / `agent` hooks, the field `if` - is named on stderr and not run, and so is a field it does not know; `async` hooks are waited for.

### Plugins

A plugin is a folder with MCP servers, hooks and skills that belong together, in the layout of Claude Code's plugins (`.claude-plugin/plugin.json`, `.mcp.json`,
`hooks/hooks.json`, `skills/<name>/SKILL.md`). What was published for Claude Code is installed as it is:

```bash
ironhive plugin install owner/repo                       # GitHub; also a git address or a folder (./my-plugin)
ironhive plugin install owner/repo --ref v1.2.0 --path clients/agent --config server_url=https://hub.example.com

ironhive plugin marketplace add owner/marketplace        # a repository with .claude-plugin/marketplace.json
ironhive plugin install hub@company                      # a plugin of the marketplace named "company"

ironhive plugin list                                     # what each brings, and its settings
ironhive plugin update [name]                            # what the source holds now
ironhive plugin configure hub server_url=https://other.example.com
ironhive plugin remove hub                               # with its settings, its data and its sign-ins
```

An installed plugin is yours, not the folder's: it is copied to `~/.ironhive/plugins/` and used in every folder, by the chat, `run`, `-p` and `run --server`, also
under `--no-workspace-config`. **Its programs run as you, without another question** - the servers it starts and the commands of its hooks - so install what you trust;
`install`, `update` and `list` show them. A run whose host names its MCP servers with `--plugins-file` uses nothing of the installed plugins. Git fetches the
sources with your own sign-ins, so a private repository works; nothing is fetched except by `install`, `update` and `marketplace add`.

- **Names** are Claude Code's: the server is `plugin:<plugin>:<server>`, its tools match `mcp__plugin_<plugin>_<server>__<tool>` in a hook's `matcher`, a skill is
  `<plugin>:<skill>` (the name to use in `skills.exclude`; `skills.enabled` chooses among your own skill folders only). A server that needs a sign-in gets one with `ironhive mcp login plugin:<plugin>:<server>`.
- **Settings** (`userConfig` in the manifest) are asked for at a terminal, or given with `--config key=value`. They are kept in a file only you can read; one marked
  `sensitive` is not shown by these commands, and a skill's text gets a note in its place. A server that needs a setting or an environment variable that is not there is not
  connected, and `plugin list` says which.
- **Variables**: `${user_config.<key>}`, `${CLAUDE_PLUGIN_ROOT}`, `${CLAUDE_PLUGIN_DATA}` (a folder that stays over an update), `${CLAUDE_PROJECT_DIR}`, and in a server's
  definition any environment variable, also as `${NAME:-otherwise}`. A hook's program has the settings as `CLAUDE_PLUGIN_OPTION_<KEY>`. A program of a plugin
  runs in the working folder and sees the run's environment, with what the folder's `.env` adds to it, like every other server and hook. `IRONHIVE_PLUGIN_ROOT` and
  `IRONHIVE_PLUGIN_DATA` name the same folders.
- **`update` follows the source**: the newest commit of the branch (or the tag or commit given with `--ref`), whatever version number it carries. If the new content cannot be used, the
  installed version stays in use. A session that is open keeps the version it started with.
- **Not used here**, and named when you install: commands, agents, language servers, output styles, dependencies on other plugins, and a skill only a person may start
  (`disable-model-invocation`). For hooks see [above](#hooks). Links inside a plugin are left out.

### Config keys

The loader accepts these top-level keys in `config.yaml`. Acronym provider sections use **lowercase** keys; unknown top-level keys are ignored with a logged warning.

Every provider block the CLI wires (`gpuStack`, `openai`, `anthropic`, `googleai`, `xai`, `ollama`, `lmstudio`, `openaiCompatible`) also takes `streamIdleTimeoutSeconds` — how long a streaming answer may stay silent, before its first token and between tokens, before the request ends with a «stream idle timeout». Unset = no limit (default); zero or negative is refused, naming the key, when that provider is set up. Unlike a whole-request deadline it tells a slow answer that is still flowing from a dead stream: for a local server on slow hardware, set it above the prompt-evaluation time before the first token (e.g. `ironhive set lmstudio.streamIdleTimeoutSeconds 300`).

| Key | Notes |
|-----|-------|
| `gpuStack` | camelCase; `carryToolImages` (default off), `instructionsPlacement` — see `lmstudio` |
| `openai` | lowercase (acronym) |
| `anthropic` | |
| `googleai` | lowercase (acronym) |
| `xai` | |
| `ollama` | `enabled`, `endpoint` (default `http://localhost:11434`, with or without `/v1`), `model`; `carryToolImages`, `instructionsPlacement` — see `lmstudio`. Served through Ollama's OpenAI-compatible `/v1` surface; no key |
| `lmstudio` | lowercase (acronym); `carryToolImages` (default off) — an image a tool returns (an MCP tool drawing a chart) is sent to the model in a user message after the tool results. These endpoints speak Chat Completions, whose tool messages hold text only, so without it the image is replaced by a note; turn it on for a vision model (llama-server with `--mmproj`, LM Studio, vLLM) - `ReadFile` then shows the model an image file too; `instructionsPlacement` (default `systemAppend`) — where a turn's own instructions go: `systemAppend` (end of the agent's prompt), `leadingUserTurn` (head of the turn's last user message — every chat template accepts it, and the prompt, tools and earlier turns stay in the server's prefix cache when only the instructions change) or `separateSystemMessage` (a second system message — Qwen 2.5/3 and Llama 3.x place it after the tools; Gemma 3, the DeepSeek-R1 distills and gpt-oss reject or drop it) |
| `openaiCompatible` | `endpoint` (with the version path, e.g. `http://gateway:8000/v1`), `model`, `apiKey` or `apiKeySource` (optional — leave both unset when the server needs none or a proxy adds it); `carryToolImages`, `instructionsPlacement` — see `lmstudio` |
| `lmsupply` | lowercase (acronym) |
| `permissions` | |
| `compaction` | |
| `webSearch` | camelCase; `publicAddressesOnly` (default on) — site exploration refuses a loopback, private or cloud-metadata address, also after a redirect, and uses no proxy; set `false` behind a proxy or for an intranet site |
| `deepResearch` | camelCase; `publicAddressesOnly` (default on) — the same rule for the pages research reads |
| `chatBehavior` | camelCase — CLI / `run --server` loops only |
| `update` | `check` (default true) — the background check for a newer release at the start of every run of the default command (interactive and `-p`); `false` contacts no release source. `IRONHIVE_UPDATE_CHECK=false` does the same and wins over the file. See **What the CLI contacts** |
| `advisor` | `provider`, `model`, `maxCalls` (per session, default 5) — off until `model` is set; CLI / `run --server` loops only |
| `historySummary` | `provider`, `model` — when compaction drops older messages, this model writes a summary of them (tool calls and results included) instead of the omission note; one model call per compaction, sent without tools or the token budget guard. Off until `model` is set; CLI / `run --server` loops only (`AddIronHive`: `IronHiveOptions.HistorySummarizer`) |
| `approval` | `timeoutSeconds` (default 300) — how long `run --server` waits for the client's `hitl_response` before closing the request as a denial; `deferAfterSeconds` (unset) — how long a request may hold its turn before the turn goes on without the call (see «A wait need not hold the session») |
| `mcp` | `elicitation.deferAfterSeconds` (unset) — how long a tool call may hold its turn while the client answers an MCP server's question (`elicitation_request`); past it the call is released and the turn goes on (see «A question need not hold the session») |
| `budget` | `maxSessionTokens`, `maxSessionCost` (USD, TokenMeter catalog prices), `warningThreshold` (default 0.8), `stopOnLimit` (default true) — per session (one CLI session, one `run --server` session), checked before every model call including each tool round; 0 = no limit (default); a call past it ends the turn with `UsageLimitExceededException` |
| `agentsMd` | `enabled` (default on), `maxCharacters` (default 32,000) — the [AGENTS.md](https://agents.md) files from the repository root (the directory with `.git`) down to the session's working directory join the system instructions, root first so the nearest wins; nothing above the repository is read; CLI / `run --server` loops only |
| `toolRetrieval` | `enabled` (default off), `maxTools` (default 10), `minRelevanceScore` (default 0.3), `minScoredSlots`, `alwaysInclude`, `stickyToolLimit` (0 = off; above 0 sends the tools a conversation already sent again unchanged until a request needs one they lack — keeps a prefix-cached server's prompt cache), `stickyChangeScore` (default 0.7 — the score a scored tool the held set lacks must reach to change it; pins, exact names and aliases always do) — when on, each request sends the model only the tools most relevant to the user's request (aliases and companion tools a tool declares count) instead of every built-in and MCP tool; CLI / `run --server` loops only. **`search`** (a subsection, needs `enabled`; `search.enabled` default off, `search.maxResults` default 5, `search.minRelevanceScore` default 0.001, `search.maxToolsPerTurn` default 20): a request that left tools out also offers the read-only `search_tools` tool, so a model that cannot find what it needs among the tools it was sent can ask for it and use it in the same turn (instead of telling the person it cannot) - the tools it returns are called through the same approval gate and permission rules as any tool, and a tool that a permission rule denies **by name** (`permissions.tools` / `permissions.mcpTools`) is never offered - not in the request's own selection, not through the search (the search names it as not permitted here); a tool whose verdict depends on the call (a shell command, a file path) is decided per call, as always. A negative `maxResults` / `maxToolsPerTurn` or a `minRelevanceScore` outside 0-1 is a configuration error; the default floor keeps every tool the search matched at all |
| `delegation` | `agentsDirectory` (default `agents`, relative to the working directory), `agents` (list of `name` · `provider` · `model` · `description` · `maxToolTurns`; empty = off), `maxDepth` (default 2), `maxConcurrent` (default 3) — each listed Ironbees agent (`agents/<name>/agent.yaml` + `system-prompt.md`) becomes a tool the working model can hand a task to. The `agent.yaml` needs a `model:` section (Ironbees refuses to load one without it); leave `deployment` out to run on the session's model. A delegated run calls its tools through the session's own approval path (permission rules, planning mode, the approval prompt) and spends the session budget; delegation tools are left out in planning mode; CLI / `run --server` loops only |
| `skills` | `roots`, `enabled`, `exclude`, `maxMetadataCharacters` (default 12,000), `acceptUnknownFields` — off until `roots` names a directory (see **Skills**) |
| `shell` | `backgroundCommands` (default on) — the model may leave a command running (`ExecuteCommand` with `background`), read what it prints (`ReadCommandOutput`) and stop it (`StopCommand`); what still runs is stopped when the CLI ends; `environment.remove`, `environment.passthrough` — the commands the model runs through the shell tool (`ExecuteCommand`) do not see the provider API keys the host reads (`GPUSTACK_API_KEY`, `OPENAI_API_KEY`, `ANTHROPIC_API_KEY`, `GOOGLEAI_API_KEY`, `GOOGLE_API_KEY`, `XAI_API_KEY`, `OPENAI_COMPATIBLE_API_KEY` — `ConfigurationManager.ProviderCredentialVariables` — the variables the providers' `env:` key sources name, and the ones the loaded MCP plugins' `headerSources` read), and neither do hooks and stdio MCP servers (a server that needs one names it in its plugin entry, `inheritEnv: [OPENAI_API_KEY]`); `remove` hides more variables, `passthrough` keeps a listed one. Everything else (`PATH`, `HOME`, your own variables) is inherited. Hiding a variable does not confine the command — it can still read any file the host can |

### What the CLI contacts

By default a run reaches only the endpoints you configured, plus one request of its own:

- **Your model provider(s)** - the `gpuStack` / `openai` / `anthropic` / `googleai` / `xai` / `ollama` / `lmstudio` / `openaiCompatible` endpoint of the provider in use (and the `advisor` / `historySummary` / delegated-agent models when you set them).
- **A release source, once per run of the default command** (the interactive session and `-p`): GitHub releases, or nuget.org for a dotnet tool install, asking for the latest version. The request carries no conversation content. Turn it off with `update.check: false` or `IRONHIVE_UPDATE_CHECK=false`; `ironhive update` and `--update` check when you ask. `run` and `run --server` do not make it.
- **Only when you use them**: MCP servers you configure, the web search / research tools, and LMSupply local inference (on when no API provider is configured, unless `LMSUPPLY_ENABLED=false`), which downloads model files on first use.

```yaml
# ~/.ironhive/config.yaml
openai:
  apiKey: sk-...
  model: gpt-4o-mini
gpuStack:
  endpoint: http://localhost:8080
  apiKey: ...
  model: gpt-4o-mini
```

```yaml
# .ironhive/config.yaml

# Context compaction is active by default — long sessions compact history
# instead of overflowing, and a single long turn is kept under a window that is known
# (makeRoomInsideTurn, default on). Tune via the compaction section:
compaction:
  useTokenBasedCompaction: true
  protectRecentTokens: 40000     # most-recent tokens always kept
  minimumPruneTokens: 20000      # only compact when at least this much is prunable
  targetRatio: 0.70              # compact down to ~70% of the context window
  maxContextTokens: 65536        # the model's window, when the catalog does not know the model (the token budget guard uses it too)
  compactOnOverflow: true        # window unknown: compact when the server reports an overflow, not against a guess

# A stronger model the working model can consult through the `advisor` tool:
advisor:
  provider: anthropic
  model: claude-opus-5
  maxCalls: 5

# A usage budget per session (tokens and/or USD):
budget:
  maxSessionTokens: 500000
  maxSessionCost: 2.00
```

## Core Library Integration

Use `IronHive.Host` for direct .NET integration:

```csharp
// Add to your project
<PackageReference Include="IronHive.Host" />

// Configure with DI
services.AddIronHiveWithOpenAI(apiKey, "gpt-4o-mini");
// Or
services.AddIronHiveWithOllama("llama3.2");

// Use
var agentLoop = serviceProvider.GetRequiredService<IAgentLoop>();
var response = await agentLoop.RunAsync("Hello");

// Streaming
await foreach (var chunk in agentLoop.RunStreamingAsync("Hello"))
{
    Console.Write(chunk.TextDelta);
}
```

See `samples/console-chat` for a complete example.

### ChatBehaviorConfig

Controls how `FunctionInvokingChatClient` orchestrates the tool-call iteration loop. Exposed in `IronHiveConfig.ChatBehavior` so you can tune per-model without forking the source. It applies to the loops the CLI and `run --server` build; the `AddIronHive` DI path has no ChatBehavior option — embedders set these caps on their own `UseFunctionInvocation` client.

| Property | Default | Notes |
|----------|---------|-------|
| `MaximumIterationsPerRequest` | 10 | Lower (5–7) for small 4K-window models; raise (15–20) for large-context models |
| `MaximumConsecutiveErrorsPerRequest` | 3 | Backstop on back-to-back tool errors; rarely hit in the CLI, where argument errors become recovery hints and the same error three times in a row ends the turn first |
| `Temperature` | none | Sampling temperature on every model call. Unset sends no temperature, so the model's own default applies (some models accept nothing else and answer HTTP 400 to any other value). A `user_message` turn's `options.temperature` replaces it for that turn |
| `RetrieveToolResults` | false | Offers `retrieve_tool_result`: a tool result that was masked or shortened is kept, and its placeholder tells the model to read it back by id instead of repeating the call (which a tool with side effects cannot). Read-only for planning mode and approval rules |
| `ApprovalProposals` | false | Offers `propose_for_approval`: the model can tell the person approving a call what it weighed - up to 5 options, the one it recommends, or one question - in the same step as the call. `run --server` carries it as `model_proposal` on the `hitl_request`, a field of its own that is the model's claim, not something the host verified (see [Human approval over the wire](#human-approval-over-the-wire)). Information only; read-only for planning mode and approval rules |
| `ShowProposalRecommendation` | false | Whether the terminal prompts (the approval panel and an MCP server's question) name the option the model recommends in its proposal. Off: the options and the model's reasons are listed in the order the model gave them, so the person decides from the call itself before reading what the model prefers. `run --server` is not affected - `recommended_option_id` is always on the wire and the client decides how to show it |
| `ReasoningWhenRepeating` | none | The reasoning level of the one model call that follows a refusal for repeating the same tool call or read, when `ReasoningEffort` is set to a lower one. A model run with reasoning off tends to make the refused call again until the turn ends as stuck. The provider has to accept a changed level within a turn |
| `ToolCallTimeoutSeconds` | none | Longest one tool call may run. Past it the call is stopped and the model reads which tool ran out of time; the same slow call three times in a row ends the turn. An approval prompt in front of the call is not timed. `run --tool-timeout <SECONDS>` overrides it for one run |
| `BusyWaitSeconds` | 30 | How long one model call waits in all for a provider that answers that it is busy (HTTP 429, 503, 529): each time as long as `Retry-After` says, or else 1, 2, 4, … seconds. When the provider asks for more than is left, the turn ends at once. Raise it for an unattended run against a server that answers one request at a time; 0 does not wait. `run --busy-wait <SECONDS>` overrides it for one run |

```yaml
# .ironhive/config.yaml
chatBehavior:
  maximumIterationsPerRequest: 7      # tune down for small/quantized models
  maxOutputTokens: 16384              # per model call (default 4096); a reasoning model spends part of it thinking
  temperature: 0.7                    # sent on every model call; unset = no temperature sent (the model's own default)
  reasoningEffort: low                # none | low | medium | high | extra_high; unset = the model's default.
                                      # none turns thinking off; the other levels are requests a server may hold loosely
  reasoningWhenRepeating: medium      # with reasoningEffort none or low: think on the one call after a refusal for repeating; unset = never
  maximumConsecutiveErrorsPerRequest: 3
  toolCallTimeoutSeconds: 60          # stop a tool call (a huge folder walk, a hung request) after a minute; unset = no limit
  busyWaitSeconds: 300                # a shared server that is often busy; default 30
  retrieveToolResults: true           # masked/shortened tool results can be read back by id (retrieve_tool_result)
  approvalProposals: true             # the model can tell the approver what it weighed (propose_for_approval -> hitl_request.model_proposal)
  showProposalRecommendation: true    # the terminal prompts also name the option the model recommends (default: options and reasons only)
  elicitationForms: true              # `run --server` clients can answer an MCP server's form-mode question (default: only URL mode is advertised)
  askUser: true                       # the model can ask the person a question with choices (ask_user -> elicitation_request, mode form, plugin `model`); also turns on form mode
```

### Context Compaction

Long sessions are kept within the model's context window automatically. When the agent loop is built
(via the CLI, the server runners, or `IronHive.Host` DI), a `ContextManager` is wired from the
`compaction` config so older history is compacted (token-based, protecting the most recent turns and
important tool outputs) instead of silently overflowing.

- Enabled by default; tune via the `compaction:` config section (see Configuration above)
- Model-aware — the context window is sized from the active model
- Embedded consumers can set `options.Compaction` on `AddIronHive(...)`; manual loop builders can wire it
  via `HostContextManagerFactory.Create(compactionConfig, modelName)` and pass the result to `AgentLoop`/`ThinkingAgentLoop`
- Tool results: `enableToolResultCompaction` (default on, results over `maxToolResultChars` = 30,000 keep head and tail) and `enableObservationMasking` (default on, results older than `observationMaskingProtectedTurns` = 3 user turns become placeholders, in batches once `observationMaskingMinimumClearTokens` = 2,000 tokens of them have piled up, so the prompt start (and a provider's prompt cache) stays the same in between; `observationMaskingProtectedTokens` also masks, inside one turn, the results past a token budget measured from the newest back — the newest round always stays whole, and a placeholder names the call so the model can call it again — or, with `chatBehavior.retrieveToolResults`, the id to read it back with `retrieve_tool_result`). Only what is sent is reduced; history keeps full results
- Complements (does not replace) `TokenBudgetChatClient`, which remains the hard backstop against per-request overflow — installed by the CLI and `run --server`; `AddIronHive` embedders add it by wrapping their client (below)

### TokenBudgetChatClient

`IChatClient` decorator that short-circuits streaming calls when the accumulated message-history size would exceed a configurable fraction of the model's context window. Prevents context-overflow silent failures on small quantized models (e.g. 4K-window Gemma E4B).

The CLI and `run --server` wrap every provider client in it (under a tool invocation pipeline with the loop guards, the permission gate and `ResilientArgumentsMiddleware`). `AddIronHive(...)` / `AddIronHiveWithOpenAI(...)` register the provider client as-is — to get the same backstop in an embedded host, wrap the client yourself (constructor below, then function invocation as shown under **ResilientFunctionInvoker**) and pass the result to `AddIronHive(chatClient)` / `options.UseChatClient(...)`.

- Sits between `FunctionInvokingChatClient` and the underlying provider
- Estimates tokens as `total-chars ÷ 4` (conservative upper bound)
- When the estimate exceeds `maxContextTokens × threshold`, emits a graceful `ChatFinishReason.Length` response instead of letting the model error silently
- Context window auto-detected via `IContextSizeProvider` if the inner client exposes it; otherwise falls back to `defaultMaxContextTokens`

```csharp
var client = new TokenBudgetChatClient(
    inner: innerClient,
    defaultMaxContextTokens: 4096,
    threshold: 0.8);   // trigger at 80 % of context window
```

### ResilientFunctionInvoker

Answers a tool call whose arguments do not bind (a required parameter missing, a value that does not convert to the parameter's type) with a `ToolCallRefusal` (`InvalidArguments`) the model can act on, instead of the marshaller's exception, enabling small quantized models to self-correct without aborting the stream. The call counts as not run: the loop reports `Success = false` and `tool_end` carries `refusal: "invalid_arguments"`. An exception the tool's own body throws is not touched, whatever its type: that call ran, and failed. It comes in two forms with one implementation.

With `IronHive.Agent`'s tool invocation pipeline, add `ResilientArgumentsMiddleware` as the last step, so it sits directly around the tool (this is what the CLI does):

```csharp
var pipeline = new ToolInvocationPipeline(
[
    new RepeatedErrorGuardMiddleware(),        // outermost: the same failure or refusal three times in a row ends the request
    new InvalidArgumentsMiddleware(),          // arguments the tool cannot take: refused before the gate
    new RepeatedCallGuardMiddleware(),
    new ApprovalGateMiddleware(modeToolFilter, approvalService),
    new ResilientArgumentsMiddleware(),            // the same refusal when the step above is turned off
]);
var client = new TokenBudgetChatClient(innerClient)
    .AsBuilder()
    .UseToolInvocationPipeline(pipeline)
    .Build();
```

With DI, `services.AddToolInvocationMiddleware<ResilientArgumentsMiddleware>()` registered after the other steps does the same for `UseToolInvocationPipeline()`.

With a plain `UseFunctionInvocation` client, set it as the `FunctionInvoker`:

```csharp
var client = innerClient
    .AsBuilder()
    .UseFunctionInvocation(configure: c => c.FunctionInvoker = ResilientFunctionInvoker.Create())
    .Build();
```

When the model sends a tool call with a missing required parameter, instead of throwing and aborting, the step returns a numbered recovery directive telling the model exactly what is missing, where to find the value, and explicitly forbidding the empty-args retry pattern. `InvalidArgumentsMiddleware`, first in the pipeline, refuses the same calls before the permission gate; this step is what answers them when that one is turned off (`ToolInvocationOptions.RefuseInvalidArguments = false`) or there is no pipeline.

### AgentServerRunner / AgentHttpRunner

Two runner implementations share the same processor delegate signature, enabling a single agent pipeline to serve either transport:

```csharp
async IAsyncEnumerable<ServerEvent> ProcessMessage(
    UserMessageRequest msg,
    CancellationToken token)
{
    // msg.Model carries the per-message model override (nullable)
    await foreach (var evt in agentLoop.RunStreamingAsync(msg.Content, token)
        .ToServerEvents(executionLog, token))
    {
        yield return evt;
    }
}

// stdin/stdout JSON Lines (used by `ironhive run --server`)
var runner = new AgentServerRunner(ProcessMessage, logger, hitlBridge: hitlBridge);
await runner.RunAsync(ct);

// HTTP/SSE (host spawns the agent and communicates via REST)
var httpRunner = new AgentHttpRunner("http://localhost:5100", sessionId, ProcessMessage, logger, hitlBridge: hitlBridge);
await httpRunner.RunAsync(ct);
```

With that handler shape the runner puts the last `context_update` in front of each message (`[WorkingPath: …]`,
`[Selected: a, b]`). A handler that also takes the context receives the user's text as sent and the context in effect when
the message arrived (null before any), and the runner adds nothing. Use it to check the user's own words before the context
goes in, then apply the runner's format with `ContextEnrichment.Apply`, or leave the context out:

```csharp
async IAsyncEnumerable<ServerEvent> ProcessWithContext(
    UserMessageRequest msg,
    ContextUpdateRequest? context,
    [EnumeratorCancellation] CancellationToken token)
{
    // check msg.Content here: it holds only what the user typed
    var input = ContextEnrichment.Apply(context, msg.Content);
    await foreach (var evt in agentLoop.RunStreamingAsync(input, token).ToServerEvents(executionLog, token))
    {
        yield return evt;
    }
}

var runner = new AgentServerRunner(ProcessWithContext, logger, hitlBridge: hitlBridge);
```

A large selection rides every turn in full, so the handler can bound it: `ContextEnrichment.Apply(context, msg.Content, new ContextEnrichmentOptions { MaxSelectedItems = 40 })`
writes the first 40 items and ends the line with how many more there are and, when they share one, their folder
(`[Selected: a, b (and 297 more in /w/reports)]`). `null` (the default) writes every item; the number is the caller's
policy, the tail's wording the library's — the tail does not name a tool, so say in your own prompt how the model can get
the rest. The runners' own plain-handler constructors apply no limit.

**AgentHttpRunner** expects these host endpoints:

| Endpoint | Method | Purpose |
|----------|--------|---------|
| `/api/agent/{id}/ready` | POST | Signal agent is up |
| `/api/agent/{id}/inbox` | GET (SSE) | Receive `ServerRequest` commands |
| `/api/agent/{id}/events` | POST | Deliver `ServerEvent` batches |

Both runners take `typeInfoModifiers`, which is how a host adds event types of its own to the `ServerEvent` stream (the built-in
set is fixed by `[JsonDerivedType]`; without a modifier, serializing an unknown subtype throws `NotSupportedException`):

```csharp
public sealed record CitationEvent(string Source, int Page) : ServerEvent;

static void AddAppEvents(JsonTypeInfo info)
{
    if (info.Type == typeof(ServerEvent))
        info.PolymorphismOptions!.DerivedTypes.Add(new JsonDerivedType(typeof(CitationEvent), "citation"));
}

var runner = new AgentServerRunner(ProcessMessage, logger, typeInfoModifiers: [AddAppEvents]);
// writes {"type":"citation","source":"guide.pdf","page":3} next to the built-in events
```

A reader — or a host that relays the stream on a wire of its own — uses the same modifier in its own options:
`new JsonSerializerOptions { TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { AddAppEvents } } }`.

`AgentHttpRunner` additionally exposes `PublishEvent` for out-of-band event delivery (e.g. provider fallback notices).

Both runners are meant to stay up unattended. A request line (stdio) or inbox message (HTTP) that is not a request — malformed
JSON, an unknown `type` — is answered with an `error` event and skipped; blank lines are ignored. The stdio runner ends only on
a `shutdown` request or the end of its input. When the HTTP inbox stream ends without a `shutdown` or the host is briefly
unreachable (5xx, 408, 429, connection errors), `AgentHttpRunner` reconnects with exponential backoff
(`InitialReconnectDelay` 1 s doubling up to `MaxReconnectDelay` 30 s), sends `Last-Event-ID` when the host numbers its events
with `id:` lines, and keeps a turn in progress running. After `MaxReconnectAttempts` consecutive failures (default 10, about
three minutes; `null` = never give up) `RunAsync` throws `HttpRequestException`, so an agent whose host is gone exits; a host
that refuses the session (404, 401, ...) fails at once. A host that wants the agent to stop sends a `shutdown` request rather
than closing the stream.
Pass `httpHandler` to route the connection through your own `HttpMessageHandler`.

#### Human approval over the wire

`HitlBridge` is an `IHumanApprovalService` (the approver `IronHive.Agent`'s approval gate asks on an `Ask` verdict) whose
human is the client. Give the same instance to the gate and to the runner:

```csharp
var hitlBridge = new HitlBridge();                    // timeout: 5 minutes by default
var pipeline = new ToolInvocationPipeline([new ApprovalGateMiddleware(policy, hitlBridge)]);
// ... build the loop's chat client with UseToolInvocationPipeline(pipeline) ...
var runner = new AgentServerRunner(ProcessMessage, logger, hitlBridge: hitlBridge);
```

While the runner runs, each asked call is sent as a `hitl_request` (between the call's `tool_start` and `tool_end`; its
`call_id` matches the `tool_start`) and the call waits. The client answers with a `hitl_response` carrying the request's
`id`: `approved: true` runs the call (with `modified_arguments` when the person edited them), `approved: false` returns
`reason` to the model as the tool's result. Several requests can wait at once; an answer without an `id` is accepted only
while exactly one waits. No answer within the timeout, a cancelled turn, a runner that stops, or no runner at all —
each is a rejection, never a pass. Session rules of your own (trust lists, "already denied this session") fit as an
`IHumanApprovalService` that decorates the bridge. `ironhive run --server` does this for you; in an interactive CLI
session the terminal answers.

**«Always approve»** lasts for that process, whether the person at the terminal chose it or a client answered with
`always_approve: true`. The terminal's choice and the request's `always_covers` name what it covers; a request without
`always_covers` cannot be remembered, so do not offer it there. What is allowed can be read and taken back: `/approvals` and
`/approvals forget <number>|all` in an interactive session, `list_approvals` and `forget_approvals` on the wire. In a host of your
own, wrap the bridge in `IronHive.Agent`'s `RememberingApprovalService` and give its `ApprovalMemory` to the runner's `Approvals`.
A late answer to a deferred request (`approval.deferAfterSeconds`) covers its own call only. For the tools the
permission rules judge on a path it covers a folder, not the tool: a directory tool (`ListDirectory`, `GlobFiles`,
`GrepFiles`), later calls pointed at the same folder, whatever they look for and including what they reach below it (a
call pointed at a subfolder asks again); a file tool (`ReadFile`, `WriteFile`, `EditFile`, `DeleteFile`), the files of
the folder that holds the file; `MoveFile`, moves between the same two folders. A directory call with no path means the
working directory. A file or move call whose path is missing, a call whose path on Windows is written with a stream name
or a device prefix, and a `GlobFiles` / `GrepFiles` call whose file pattern has a `..` segment (it looks outside the
folder) are asked every time and not offered the choice. The shell is covered for the one command that was shown, character for
character: another command, or the same one with one more argument, asks again. Every other tool (MCP tools) is covered as a whole.

The question shows every argument: a command whole and on its own lines, `EditFile` and `WriteFile` as the lines that go (`-`) and
come (`+`), against the file there now. A value over 6,000 characters shows its two ends and how much is between them, and the
answers then start with «Show the whole text first». Control characters, and the ones that hide or reorder text, are written as
`\u{001B}`.

**What the model weighed (opt-in).** With `chatBehavior.approvalProposals: true` (or `ApprovalProposalTool.Create()` in a loop of
your own) the model can propose, in the same step as an asked call, the alternatives it weighed, the one it recommends, or one
question. The model cannot know which of its calls ask for approval, so say it in your instructions ("Every WriteFile call needs the user's approval. In the same step as each WriteFile call, also call propose_for_approval with tool set to WriteFile, the alternatives you weighed and your recommendation"): measured against a real model it proposed for every call when told this, and for none when told only that approval may be needed or nothing at all; the order of the two calls within the step does not matter.
The `hitl_request` then carries it as `model_proposal` - `options` (`id`, `label`, `rationale`),
`recommended_option_id?`, `criterion_question?` - and omits the field when the model made none. It is the model's claim, and
unlike `tool_name`, `arguments` and `level` nothing verified it: text planted in a tool result or a fetched document can steer
it. Show it apart from the call, as plain text - never as markup or a link - and never let it stand in for the answer; it is
information only and changes no verdict. It is bounded (at most 5 options; id 32, label 80, rationale 400, question 200
characters) and is not written to the session's approval-wait record, so a request re-offered after a restart carries none.

**When the approval is an MCP server's question** (the policy allows the tool and the server answers the call with a URL-mode
elicitation - an external approval gate), the `hitl_request` never happens; the same proposal rides the `elicitation_request` as
`model_proposal`, for the call it holds up (`call_id` / `tool`). Same shape, bounds and rule, the same opt-in, and the same
caution: the server's `message` and `url` are what the server said, `model_proposal` is the model's claim - show it apart, as plain
text. It is absent when the request cannot be tied to exactly one call. At the terminal the question is followed by a block
labelled as written by the model and not checked.
In an interactive terminal session the prompt shows it in a panel of its own, labelled as written by the model and not checked, below the tool, risk and arguments - its text printed as plain text, never read as markup.

**Resuming a session in a host of your own.** `run --server --session-id <ID>` restores the conversation when the same id
starts again. A host of your own (its own `AgentServerRunner` or `AgentHttpRunner` around an `IAgentLoop`) does the same
with three calls: open the session by its id, restore it into the loop, and pass each turn's stream through a
`SessionTurnRecorder`, which writes the turn as it runs. Tool calls and their results are written too, so a restarted agent
remembers what its tools returned, not only the text.

```csharp
var session = await sessions.OpenSessionAsync(sessionId, projectPath, model, ct);   // loads it, or creates it under that id
await loop.InitializeHistoryAsync(await sessions.RestoreContextAsync(session, ct), ct);
var recorder = new SessionTurnRecorder(sessions, session);

// each turn
await foreach (var chunk in recorder.RecordAsync(prompt, loop.RunStreamingAsync(prompt, ct), ct))
{
    // map the chunk to ServerEvents as usual
}
```

A session id is letters, digits, `-` and `_` (at most 128), because it names the session's file. A turn that stops
mid-way keeps what it wrote, with `SessionTurnRecorder.InterruptedMarker` after its text; continuations go through
`RecordContinuationAsync`. Use this when the agent should own the conversation. When a client keeps the conversation
itself, it passes its messages to `InitializeHistoryAsync` instead; see IronHive.Agent's README, «A host that keeps the
conversation itself».

**A wait outlives the process.** A human may answer hours later, after the server restarted. With a recorded session
(`run --server --session-id <ID>` records every turn), each asked call is written to the session before its request is
sent — the call and the request (`approval_wait` in the transcript) — and settled when answered (`approval_closed`). A
process that stops while a call waits leaves the turn suspended, not interrupted. The next `run --server` with the same
`--session-id` sends the same `hitl_request` again, with the same `id`, before it reads any message (messages that
arrive meanwhile queue behind it); the answer runs the call through the session's tool pipeline — the same gate, guards
and tool as in a live turn — and the model finishes the turn. The timeout counts from when the request was first sent:
a wait older than `approval.timeoutSeconds` resumes as a denial without asking. A host of your own gets the same with
`hitlBridge.WaitLog = recorder` (a `SessionTurnRecorder`), `ISessionManager.GetPendingApprovalsAsync` at start, and
`runner.ResumeTurn = token => SuspendedTurnResumer.ResumeAsync(loop, pending, hitlBridge, recorder, tools, pipeline, token).ToServerEvents(null, null, hitlBridge.IsAwaitingInput, token)` — on `AgentServerRunner` or `AgentHttpRunner`; it runs once.

**A wait need not hold the session.** With `approval.deferAfterSeconds` set (unset by default — the request waits in its
turn), a request not answered within that time is deferred: the call does not run, its `tool_end` arrives with
`Success: false` and `Refusal: awaiting_approval` (the model reads that the call waits for approval and its outcome comes
later), and the turn ends normally — the next `user_message` is answered while the `hitl_request` stays open. When the
request is answered, or `approval.timeoutSeconds` passes (counted from when it was first sent), the server opens a turn of
its own: the call runs once through the session's tool pipeline, a second `tool_end` for the same `CallId` carries the
outcome, and the model gets a message telling it what became of the call and goes on from there. Set `timeoutSeconds` to
how long a person may take (hours) and `deferAfterSeconds` to how long a client should wait inline (seconds). With a
recorded session a deferred request survives a restart: the next process sends it again with the same `id` and it holds no
turn. A host of your own gets the same with `new HitlBridge(timeout, deferAfter: …)` and
`runner.DeferredAnswerTurn = (answer, token) => DeferredApprovalTurn.RunAsync(loop, answer, hitlBridge, recorder, tools, pipeline, token).ToServerEvents(null, null, hitlBridge.IsAwaitingInput, token)`,
and at start `hitlBridge.RestoreDeferred(wait)` for each pending wait with `Deferred` set (the others go to `ResumeTurn`).

**A question need not hold the session.** (`run --server` only; the interactive CLI and one-shot `run` ignore the option. Turn it on
only with a client that handles an `elicitation_request` that outlives the `turn_end` of the turn that raised it, and a second
`tool_end` for a `CallId` it has already seen; a client that does not would show the call as failed and the question as stuck.
It needs IronHive.Agent 0.84.0 or later.)
An MCP server that needs a person before a call can finish (an approval link, a first-use
sign-in) holds the call - and its turn - until the `elicitation_response` arrives. With `mcp.elicitation.deferAfterSeconds` set
(unset by default - the call waits in its turn), a call that has waited that long for the answer is released: its `tool_end`
arrives with `Success: false` and `Refusal: awaiting_input` (the model reads that the call waits for the person), the turn ends
normally, the next `user_message` is answered, and the `elicitation_request` stays open under its `Id`. When it is answered,
the server opens a turn of its own: the call is sent again to its MCP server with the person's answer (the stored arguments and
the server's own state), a second `tool_end` for the same `CallId` carries the outcome - the server judges the answer and its
state, so a refusal of a state it no longer honours is that outcome - and the model gets a message telling it what became of the
call. The person need not answer through a client: when the MCP server reports the question answered
(`notifications/elicitation/complete` naming its `ElicitationId`), the call is sent again as if a client had answered `accept` -
the same turn, the permission rules asked once more, the same expiry - and the server judges whether the step was really done; a
client's answer that arrives as well finds the question already taken. A notification that names no released call is ignored.
It needs the IronHive.Agent release that adds `IMcpPluginManager.ElicitationCompleted` for this. A server that asks again ends the call as awaiting again, with a new `elicitation_request` and no message to the model. The
question expires `approval.timeoutSeconds` after it was first sent (set that to how long a person may take; a
`deferAfterSeconds` at or above it never releases, because the wait ends at that limit first); an expired call is
not sent again, its second `tool_end` carries `Refusal: timed_out`, and the model is told. An answer that cannot be used is not
spent: while the call's plugin is not connected (not yet connected after a restart, or dropped), the second `tool_end` carries
`Refusal: awaiting_input` with the reason and the same `elicitation_request` is sent again under the same `Id` — answer it again
once the plugin is back. Before the call is sent again the permission rules are asked once more (nobody is asked to approve it
again); a call they now deny is not sent and its `tool_end` carries `Refusal: denied`. If the process stops while the call is
being sent, the restored conversation still reads that the call has not run, and whether the server received it is not known.
`deferAfterSeconds` must be positive. Only a call that is the only one in flight on its server is released, and a question the
server asks on its own is never. With a recorded session a released call survives a restart: the next process sends the question
again with the same `Id`. A host of your own sets `hitlBridge.ElicitationDeferAfter` before the plugins connect, calls
`hitlBridge.Observe(pluginManager)`, sets `runner.AwaitingInputTurn = (answer, token) => AwaitingInputTurn.RunAsync(loop, answer, hitlBridge, pluginManager, recorder, policy: toolCallPolicy, cancellationToken: token).ToServerEvents(null, null, hitlBridge.IsAwaitingInput, token)`,
and at start `hitlBridge.RestoreAwaitingInput(AwaitingInputWait.FromTranscript(entry))` for each
`ISessionManager.GetPendingAwaitingInputsAsync` entry.

**Stopping while a turn waits.** A `shutdown` request or the end of the input while a turn waits for an approval: with a
recorded session the turn ends with `stop_reason: suspended` and the wait stays on record — the next process with the same
`--session-id` offers it again and finishes the turn, as after a crash; messages queued behind that turn are not run and
each gets an `error` with `Code: not_processed` (send it again). Without a session the wait is denied at once (before 0.61.0
the stop waited for the approval timeout).

**Skills.** `skills:` in `config.yaml` (`roots: [~/.ironhive/skills, .ironhive/skills]`, optional `enabled`, `exclude`, `maxMetadataCharacters`, `acceptUnknownFields`) loads Agent Skills (`SKILL.md` bundles per the [specification](https://agentskills.io/specification)): every skill's name and description is in the system instructions, and the model calls `load_skill` for a body — only from inside the skill's directory. Skills the specification's validator rejects are not loaded (`acceptUnknownFields: true` admits bundles carrying another client's frontmatter keys). A rejected `SKILL.md` is named with its reason in the start-up log (a warning; a configured root that does not exist is information) and under **Skills** in `ironhive doctor` - the agent does not use it, so without those lines it would only be missing. The `load_skill` tool is added by the CLI / `run --server` loop factory, and by the library `AddIronHive(...)` path when skills are registered: `services.AddAgentSkills(new SkillsConfig { Roots = [...] })` registers the `SkillsLoader`, puts the skills' metadata in the instructions, and — when at least one skill was found — `AddIronHive` adds `load_skill` to `options.Tools` (not twice, if you already put `SkillsLoader.LoadTool` there).

**Permissions.** Every tool call runs through the permission rules (`IronHive.Agent`'s `ApprovalGateMiddleware`, a step of the tool invocation pipeline installed on the chat client): `Allow` runs the tool, `Deny` returns the reason to the model, `Ask` prompts on the console — or, in `run --server`, is sent to the client as a `hitl_request` (see [Human approval over the wire](#human-approval-over-the-wire)). Planning mode is enforced at the same gate: while the session is planning, only read-only tools run. A console prompt needs a terminal — a piped one-shot (stdin or stdout redirected, no server client) rejects an `Ask` verdict with a reason instead, so a prompt never lands in an output stream. Your rules are the `permissions` section of the global `~/.ironhive/config.yaml` (camelCase keys like the rest of the file — `externalDirectory`, `mcpTools`, `readOnlyTools`, `askBeforeDelete`, `defaultAction` — or the names below), otherwise the built-in defaults; a project's rules are held against them as a second set that can only make a verdict stricter. The project's come from its `.ironhive/permissions.yaml` (or `.yml` / `.json`; a top-level `permissions:` section holding the keys `read`, `edit`, `bash`, `external_directory`, `mcp_tools`, `tools`, `read_only_tools`, `ask_before_delete`, `default_action` — keys written at the top level are refused) when it exists, otherwise from the `permissions` section of its `config.yaml`; its `read_only_tools` are not used. A file given with `--permissions-file` replaces both. `mcp_tools` matches the tools of connected MCP servers by the names their servers give them; `tools` matches by tool name any other tool with no dedicated category, and an unmatched tool falls to the default action (`ask` by default — so an unknown tool is asked about, not run). `ask_before_delete` (`true` by default) asks before deleting a file even where the `edit` rules allow it; `false` lets the `edit` rules decide deletes.

**Protocol types** (`ServerRequest` → agent, `ServerEvent` → host):

| Type | Discriminator | Key fields |
|------|---------------|-----------|
| `UserMessageRequest` | `user_message` | `Content`, `Id?` (the client's name for the message — see «Messages that wait» below), `Model?`, `Options?` (`TurnOptions`: `tool_names`, `tool_mode`, `reasoning_effort`, `temperature`, `max_output_tokens`, `instructions`, `max_iterations` — see below) |
| `ContextUpdateRequest` | `context_update` | `WorkingPath?`, `SelectedItems?` — the runners put the last update in front of each later `user_message`: `[WorkingPath: …]` and `[Selected: a, b]` (a handler that takes the context gets the message as sent — see [AgentServerRunner](#agentserverrunner--agenthttprunner)) |
| `HitlResponseRequest` | `hitl_response` | `Approved`, `Reason?`, `Id?` (the request being answered), `ModifiedArguments?`, `AlwaysApprove?` (remember what the request's `always_covers` named), `ThisCallOnly?` (the yes covers this one call only - an approver that decides one act at a time sets it, so a policy wrapped around the approval service does not widen it) |
| `ElicitationResponseRequest` | `elicitation_response` | `Action` (`accept` — the person finished at the URL · `decline` · `cancel`; `ElicitationActions`), `Id?` (the `elicitation_request` being answered; without it, the only one waiting), `Content?` (`content` - for a `form` request answered with `accept`: the values by field name, defaults included; the host checks it against the request's schema, and a wrong answer comes back as an `error` coded `invalid_elicitation_content` while the question stays open) |
| `ToolResultRequest` | `tool_result` | `Results` (`results`: one `{ call_id, output, is_error? }` per call, **every** pending call of the waiting turn in one request) — the answer to a turn that ended `awaiting_host_tools`, see «Tools the client runs» below |
| `ListApprovalsRequest` | `list_approvals` | `Id?` (echoed) — what is always approved now; answered at once with `approval_list`, also while a turn runs |
| `ForgetApprovalsRequest` | `forget_approvals` | `Keys?` (from `approval_list`; without it, all), `Id?` — asks again for the calls these covered; answered with the `approval_list` that is left |
| `ListSessionsRequest` | `list_sessions` | `Id?` (echoed), `ProjectPath?` (default: the server's project), `Limit?` (1–100, default 20), `Cursor?` — the stored sessions, newest first; read-only, answered at once even while a turn runs |
| `ReadSessionRequest` | `read_session` | `SessionId`, `Id?` (echoed), `Cursor?`, `Limit?` (1–500, default 100) — one stored conversation, oldest entry first; an unknown session answers an `error` coded `session_not_found` |
| `CancelRequest` | `cancel` | — |
| `ShutdownRequest` | `shutdown` | — |
| `SessionStartedEvent` | `session_started` | `SessionId` — first line `run --server` writes, before any request is read (`--session-id` value, or a generated id) |
| `UserMessageAcceptedEvent` | `user_message_accepted` | `Id`, `Content` (as sent), `AcceptedAt` — a `user_message` with an `id` was taken from the input; only for a message with an `id` |
| `TurnStartedEvent` | `turn_started` | `Id` — the turn of that message begins; the events up to the next `turn_end` are its own |
| `SessionListEvent` | `session_list` | `Id?`, `Sessions` (`Id`, `StartedAt`, `LastActiveAt`, `Status` (`active`\|`ended`\|`error`\|`forked`), `Model`, `MessageCount`, `Preview?` — the opening of the first user message), `NextCursor?` (null on the last page). A server with no session store answers `error` coded `not_supported` |
| `SessionPageEvent` | `session_page` | `Id?`, `SessionId`, `Entries` (`RecordedAt?`; `Kind`: `user` · `assistant` (`Text`; one entry for each text, where the model wrote it among its calls) · `tool_use` (`Tool`, `Input?`, `CallId`) · `tool_result` (`CallId`, `Text`, `IsError`, `Refusal?` — the code the live `tool_end` carried, absent for an ordinary result) · `call_outcome` (`CallId`, `Tool`, `Outcome`, `Refusal?`, `Text`) · `accepted` (`Id`, `Text`, `Started`); a `user` entry has the `Id` its message was sent with — the protocol's own shape, not the transcript file's), `NextCursor?`. A `tool_result` refused as `awaiting_input` / `awaiting_approval` is a released call, not a failed one. A `call_outcome` is the engine's note to the model about such a call (nobody typed it), with `outcome` = `finished` · `failed` · `not_run` · `unconfirmed` (it may have acted: cancelled, lost, timed out, or a server's question that never led to the call's result) · `awaiting_input` (`CallOutcomeCodes`) |
| `ToolStartEvent` | `tool_start` | `Tool`, `Input?` (the arguments the model sent, as JSON; absent for a call without arguments), `CallId?`, `HostRun?` (`host_run: true` for a tool the client declared in `host_tools` - the server does not run it; omitted otherwise) |
| `HitlRequestEvent` | `hitl_request` | `Id`, `Action`, `Target`, `Description`, `ToolName?`, `Arguments?`, `CallId?` (matches the `tool_start`), `Level?`, `DelegatedBy?` (the `delegation:` agent that asked; absent for the session's own calls), `AlwaysCovers?` (what `always_approve` would cover; absent when it would not be remembered), `ModelProposal?` (the model's own proposal for the call - a field of its own, unverified, absent unless `chatBehavior.approvalProposals` is on and the model made one), `DeclaredHints?` (`declared_hints`: `read_only`, `destructive`, `idempotent`, `open_world` as the tool's MCP server declares them; what it did not declare is absent) — a call waiting for approval; answer with `hitl_response` |
| `ApprovalListEvent` | `approval_list` | `Id?`, `Approvals` (`key`, `label` for a person, `allowed_at`; oldest first) — answers `list_approvals` and `forget_approvals` |
| `ElicitationRequestEvent` | `elicitation_request` | `Id`, `Plugin` (the MCP server asking), `Mode` (`url`, or `form` when `chatBehavior.elicitationForms` is on), `Message`, `Url?`, `RequestedSchema?` (`requested_schema` - for `form`: the flat MCP schema the person is asked for, with strings / numbers / booleans / single- and multi-select enums, titles and defaults), `ElicitationId?` (the server's own id), `CallId?` and `Tool?` (the tool call the server was running when it asked, matching its `tool_start` — present only when the server had exactly one call in flight, so a client never has to guess) — an MCP server needs a person before a tool call can finish (it answered the call with `input_required`, or sent `elicitation/create`): show the message and the link, answer with `elicitation_response`. `accept` sends the same call again with the server's state and it completes; the wait stays inside the turn and ends as `cancel` after `approval.timeoutSeconds` - unless `mcp.elicitation.deferAfterSeconds` is set (`run --server` only), when a call that has waited that long is released while this request stays open: see «A question need not hold the session» (a form answer to a released call is checked against the schema the same way). `ModelProposal?` (`model_proposal` — what the model weighed for that call, the model's own claim, as on `hitl_request`; absent unless it made one for the one call this request holds up). Only URL mode is advertised unless `chatBehavior.elicitationForms` is on; a form-mode request is declined otherwise. A form is for a few non-sensitive values - never secrets (a server asks for those in URL mode): show which server asks (`plugin`), fill in the defaults, and let the person review the answer before it is sent. On the terminal the CLI shows the message and the link and asks «Done» / «Decline»; it does not show forms (only a client on the wire answers them). With `chatBehavior.askUser` the **model** asks the same way: `plugin` is `model` (never a server's name), `tool` is `ask_user`, and `call_id` ties the question to the model's call; `ask_user` refuses when no client is attached (the model decides itself) |
| `ToolEndEvent` | `tool_end` | `Tool`, `Success`, `Output?` (≤ 8 KB), `CallId?` — one per tool call once its outcome is known, before `turn_end`; `CallId` matches the `tool_start`. A call the permission gate refused arrives with `Success: false` and the refusal as `Output` (`Permission denied: …` / `Approval rejected: …`). `Refusal?` says why without the text (`ToolRefusalCodes`: `denied` · `approval_unavailable` · `rejected` · `result_withheld` · `invalid_arguments` · `repeated_call` · `repeated_error` · `repeated_result` · `timed_out` · `awaiting_approval` — not run yet, a later `tool_end` for the same `CallId` carries the outcome · `awaiting_input` — the call waits for the person to answer an MCP server's question (`mcp.elicitation.deferAfterSeconds`), a later `tool_end` for the same `CallId` carries the outcome · `unknown_tool` — the call named a tool the turn did not offer · `mixed_round` — one model round called both a tool the server runs and a tool the client declared, so the agent ran none of them; the server answers every call of that round with this failure and the turn goes on, so the model calls them separately); null when the tool ran. `Stats?` is what the tool reported about its own work (`ToolCallStats.Report` in IronHive.Agent — counts, flags, short labels, keyed by the tool; ≤ 16 keys), omitted when it reported nothing; client-only, never in `Output` or sent to the model |
| `ThinkingDeltaEvent` | `thinking_delta` | `Content` — extended-thinking text, its own stream, never folded into `text_delta` |
| `FallbackServerEvent` | `fallback` | `Kind` (`retry`\|`fallback`\|`exhausted`), `Category`, `Message`, `ProviderIndex`, `TotalProviders`, `Attempt`, `MaxAttempts` |
| `TextDeltaEvent` | `text_delta` | `Content` |
| `AddendumEvent` | `addendum` | `Content` — a turn observer's note, at most once per turn, after the last `text_delta` and before `turn_end`; not the model's words, never in history |
| `TurnEndEvent` | `turn_end` | `InputTokens?`, `OutputTokens?`, `TotalTokens?` (summed across every model round-trip in the turn; null when the provider reported no usage), `CachedInputTokens?`, `CacheWriteInputTokens?` (parts of the input; null when the provider does not report them), `StopReason?` (`StopReasons`: `completed` · `output_limit` · `content_filter` · `tool_terminated` · `awaiting_host_tools` · `step_limit` · `wrapped_up` (the turn reached the step limit and was closed by the agent's `WrapUpAtStepLimit` request) · `cancelled` when the client cancelled it · `suspended` when the server stopped while the turn waited for an approval it keeps; null when the turn failed — a timeout is a failure, with an `error` before it), `DurationMs?`, `CostUsd?` (each round-trip priced at the model's TokenMeter catalog rates, cached input at the cache-read rate; null when the model has no catalog price or no usage was reported) |
| `ErrorEvent` | `error` | `Message` (for people; may be reworded), `Id?` (the `id` of the `list_sessions` / `read_session` request it answers, as the successful answer echoes it, or of the `user_message` whose turn failed; an unreadable line, or the turn of a message without an `id`, has none), `Code?` (for code to branch on — `ErrorCodes`: `context_limit` · `rate_limit` · `billing` · `auth` · `network` · `timeout` · `request_rejected` · `tool_execution` · `file_system` · `internal` · `unknown`, `unreadable_request` for a request line that was skipped, `not_processed` for a message the server stopped before running, and `start_failed` for a server that could not start its loop - its only event, then the process exits 1 with the same sentence on stderr, and for tools the client runs: `no_pending_host_tools` · `host_results_mismatch` · `host_tools_pending` · `invalid_host_tools`). The runners classify a failed turn with the agent's `IErrorRecoveryService` (`ErrorClassifier` on `AgentServerRunner`/`AgentHttpRunner`) |

`IronHive.Host.Protocol` also declares `agent_selected` (`AgentSelectedEvent`), `plan_created`, `plan_step_started`,
`plan_step_completed` and `plan_completed` (`Plan*ServerEvent`). No runner emits them today — they are reserved; a client
may accept them but should not wait for them. In the plan step events, `stepIndex` is the step's 1-based number: its position in the
last `plan_created`'s `stepDescriptions` plus one.

**Evolving the protocol.** The protocol grows by addition: new request and event types, and new optional fields on existing ones,
arrive without removing or renaming what a release already shipped. A host should ignore event types and fields it does not know.
A request this server does not know, or any line it cannot read, is answered with an `error` coded `unreadable_request` and the
session carries on - the line is skipped and nothing else is affected (the stdio and the HTTP runner behave the same). So a host
that wants a newer request against a server of unknown age sends it and reads the answer; there is no version or capability
negotiation, and none is planned until a host needs to know before it asks.

**Messages that wait.** Turns run one at a time, so a `user_message` sent during a turn waits for it. Give each message an `id` and
every reader of the stream can show it, not only the client that sent it: `user_message_accepted` comes at once and in the order of
the input, also in the middle of a turn, and before any event of the message's own turn. The message waits until the `turn_started`
with its `id`, or an `error` coded `not_processed` with its `id` (the server stopped first). The server does not compare ids; keep
them distinct. `run --server` also writes the message to the session when it takes it, so a killed process loses nothing: `read_session`
has an `accepted` entry with its `id`, whose `started` is false while the message waits or if it was never processed. Its `user` entry,
once the turn begins, has the same `id`. A restarted server does not process it; the person decides. An embedded runner does this when
its `MessageLog` is set to the session's `SessionTurnRecorder`. The answers to `list_sessions` and `read_session` keep no order with these events or with each other.

**Per-turn options.** `UserMessageRequest.Options` narrows or tunes one turn: `tool_names` (a subset of
the agent's registered tools; `[]` = no tools this turn), `tool_mode` (`auto` | `none` | `require_any` |
`require:<tool>`), `reasoning_effort` (`none` | `low` | `medium` | `high` | `extra_high`),
`temperature`, `max_output_tokens`, `max_iterations` (a cap on the turn's tool rounds, at least 1: after that many rounds the
turn gets one more model call without tools and ends on its text answer with `stop_reason: step_limit`; the agent's configured
cap - `chatBehavior.maximumIterationsPerRequest`, `--max-iterations` - stays the ceiling, so a larger value changes nothing, and
a value below 1 is answered with an `error`). The merge is field by field: a set field replaces the agent's
configured value for this turn only, an unset field keeps it, and the next request without `options`
is back on the agent's configuration — nothing is remembered across turns. A tool name that is not
registered, or an unknown mode/effort, is answered with an `error` event, never silently dropped. A
request without `options` is byte-identical to the pre-0.21.0 wire form.

`instructions` is a second text channel for the turn, apart from `content`: the client's own directives (an operator's
standing instructions, rules it compiled) beside user text that may come from someone untrusted. They reach the model as
system text alongside the agent's system prompt (Microsoft.Extensions.AI `ChatOptions.Instructions`) and are never added
to the conversation history — a guard that reads the user's text does not read them, and the next turn does not carry
them. Send them with every turn that should have them; keeping them identical from turn to turn keeps the prompt prefix
stable for providers that cache it.

**Tools the client runs.** A client that is the only place a tool can run - a browser page reading its own state, an IDE applying an
edit - declares it in the turn's options and answers the model's calls itself; the server keeps the loop, the model gateway, the
guards and the history.

1. `user_message` with `options.host_tools`: `[{ "name", "description", "input_schema" }]` (an object schema). The tools are
   offered to the model beside the agent's own for this turn and its continuations - nothing is remembered for the next message.
   A name that is already a tool of the agent, a repeated name, a name with anything but letters, digits, `_` and `-` (at most 64),
   a schema that is not an object, more than 32 tools, a description over 1024 characters or a schema over 8192 characters is
   refused with an `error` coded `invalid_host_tools` and the turn does not start - never trimmed.
2. When the model calls one of them the stream carries a `tool_start` with `host_run: true` and the turn ends with
   `turn_end` `stop_reason: awaiting_host_tools`. No `tool_end` comes for those calls: the server does not know the outcome.
3. The client runs the tools and sends **one** `tool_result` that answers every pending call (`call_id`, `output`, `is_error?`).
   The turn continues on the same stream and ends with its own `turn_end`; the model may call client tools again, which waits again.
4. What does not fit leaves the wait open: a `tool_result` with nothing waiting (or sent twice) is `no_pending_host_tools`; one that
   misses a pending call, repeats one or names one that is not pending is `host_results_mismatch` (the message lists the ids) and
   nothing is applied; a `user_message` while calls wait is `host_tools_pending` (the conversation ends on calls nobody answered).
   Each refused message ends like any failed one: the `error`, then a `turn_end` without a `stop_reason`.
5. `cancel` while calls wait closes them as failed - a `tool_end` with `success: false` per call, no `turn_end` (the turn already
   ended) - so the conversation stays valid and the next message runs. A server that stops while calls wait does not resume
   them: a restored session closes the unanswered calls as failed (the next request is valid).
6. A model round that calls both a client tool and a tool the server runs is returned whole by the agent, with none of the calls
   run; the server closes it itself (`tool_end` `refusal: mixed_round` for each call) and goes on in the same turn, at most three
   times - after that the turn ends `step_limit`.

Known limits. A refused `tool_result` (or message) ends with the `error` and then a `turn_end` without a `stop_reason`, while the
wait stays open - read the `error` code before treating a `turn_end` as the end of the wait. A turn that declares `host_tools` sends
the agent's whole tool list (no tool retrieval or schema compression for that turn). Answering client tools re-initializes the
conversation the agent sends, so compaction state restarts after each answer. The client's output is stored and sent as it is: it is
not size-bounded here and not passed through a tool-result guard. The operator's per-tool permission rules do not apply to
declared tools - the server never runs them. A `tool_mode` that forces a call (`require_any`, `require:<tool>`) applies to the turn's
first request only.

A server built without this (an older host) answers the first `tool_result` with `error` / `unreadable_request` (see «Evolving the
protocol»); a client reads that as «this server cannot take client tools». The embedder wires it with `HostToolTurns`
(`IronHive.Host.Server`) behind `AgentServerRunner.HostToolResultTurn` / `HostToolCancelTurn`; `run --server` does. A turn that
declares no `host_tools` is exactly what it was before.

## Samples

| Sample | Path | Description |
|--------|------|-------------|
| Console Chat | `samples/console-chat/` | Core library direct integration |
| Web Chat | `samples/web-ai-chat/` | Next.js + CLI subprocess |

```bash
# Console Chat
cd samples/console-chat
dotnet run

# Web Chat
cd samples/web-ai-chat
npm install && npm run dev
```

## Development

### Requirements

- .NET 10 SDK
- Git

### Build & Test

```bash
dotnet build
dotnet test
```

### Project Structure

```
ironhive-host/
├── src/
│   ├── IronHive.Host.Protocol/  # Thin turn-stream contracts (zero-dep NuGet)
│   ├── IronHive.Host.Turns/     # Turn engine: an agent loop's turns as protocol events (NuGet)
│   ├── IronHive.Host/           # SDK / core library (NuGet)
│   │   ├── Config/              # Configuration classes
│   │   ├── Extensions/          # DI helpers
│   │   ├── Providers/           # LMSupply, IronHive chat client providers
│   │   ├── Server/              # AgentServerRunner, AgentHttpRunner (references Host.Protocol)
│   │   ├── Session/             # Session management
│   │   └── Tools/               # Built-in tools, ResilientArgumentsMiddleware/ResilientFunctionInvoker, TokenBudgetChatClient
│   └── IronHive.Cli/            # CLI application (tool command: ironhive)
├── samples/
│   ├── console-chat/            # .NET Core integration
│   └── web-ai-chat/             # Next.js + subprocess
└── tests/
```

## Contributing

Issues and pull requests are welcome. This project is pre-1.0 (`0.x`) — breaking changes land
freely for structural correctness. The scope is the hosting surface described in the introduction
above; please open an issue to discuss a feature before sending a PR. `dotnet build && dotnet test` (see [Development](#development)) should
pass before opening a PR.

## Related Projects

- [ironhive](https://github.com/iyulab/ironhive) — LLM abstraction
- [ironbees](https://github.com/iyulab/ironbees) — Multi-agent management
- [memory-indexer](https://github.com/iyulab/memory-indexer) — Semantic memory MCP
- [code-beaker](https://github.com/iyulab/code-beaker) — Code execution platform

## License

MIT
