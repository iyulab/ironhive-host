# Changelog

All notable changes to this project are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.0.0/),
and this project adheres to 0.x pre-1.0 versioning (breaking changes are expected).

## 0.107.0 — 2027-01-02

### Added
- **`--busy-wait <SECONDS>` and `chatBehavior.busyWaitSeconds`** (default 30): how long one model call waits in all for a provider that answers that it is busy.
- **The context settings `compaction.unreducedToolResults`, `unreducedToolResultTokens` and `summaryInstructions`** are read from the configuration.

### Fixed
- **Breaking (observed): a busy provider (HTTP 429, 503, 529) no longer ends a run after one retry.** One model call asks again for up to 30 seconds in all, each time
  after the wait the provider asks for or else 1, 2, 4, … seconds. Migration: none; `--busy-wait 0` does not wait.
- **Breaking (observed): a loaded skill's text is no longer cut or masked on a small window, and compaction keeps a short answer with the question it
  answers.** Migration: none; `compaction.unreducedToolResults: []` reduces a skill's text as before.
- **`ExploreSite` tells a robots.txt that could not be read from a site that disallows everything.** For a server error, a refused connection or a timeout
  the model read `Rules: 1` and no sitemaps, as if the site had written `Disallow: /`; it now reads that the file could not be read, and why.

### Dependencies
- Re-pinned sibling package(s) `LMSupply.Generator` 0.147.0 -> 0.148.0.
- Re-pinned sibling package(s) `WebLookup` 0.7.0 -> 0.8.0.
- Re-pinned sibling package(s) `WebFlux` 0.35.0 -> 0.36.0.
- Re-pinned sibling package(s) `IronHive.Agent`, `IronHive.Agent.Ironbees`, `IronHive.DeepResearch` 0.106.0 -> 0.107.0.
- Re-pinned sibling package(s) `LMSupply.Generator` 0.148.0 -> 0.149.0.

## 0.106.0 — 2026-12-30

### Fixed
- **Breaking (observed): one round of several tool calls no longer overflows a known context window.** The results of the newest round were always sent whole,
  so a few file listings asked for at once could end the run on a small local model. When compaction is not enough, that round's results now share what is
  left: small ones stay whole, larger ones keep their beginning and end around a note that says what was left out. A request the server refused as too long is
  shortened the same way before the one retry. Migration: none; `compaction.makeRoomInsideTurn: false` sends the round whole as before.
- **`retrieve_tool_result` (`chatBehavior.retrieveToolResults`) returns at most a quarter of a known window per read**, less beside a large prompt, and gives
  the right result when a server uses a call id again.

### Dependencies
- Re-pinned sibling package(s) `WebFlux` 0.34.0 -> 0.35.0.
- Re-pinned sibling package(s) `IronHive.Agent` 0.105.0 -> 0.106.0, `IronHive.Agent.Ironbees` 0.105.0 -> 0.106.0, `IronHive.DeepResearch` 0.105.0 -> 0.106.0, `LMSupply.Generator` 0.146.0 -> 0.147.0.
- Re-pinned `ModelContextProtocol` 2.4.1 -> 2.5.0, `OpenTelemetry` and its OTLP exporter 1.21.0 -> 1.22.0, `Spectre.Console` and `Spectre.Console.Cli` 0.57.2 -> 0.58.0.

## 0.105.0 — 2026-12-29

### Security
- **Breaking (observed): the model opens public internet addresses only, in site exploration and in deep research.** The model or a search result names the
  address, and it could be a loopback, private or cloud-metadata one, directly, by a name that resolves to it or by a redirect. Nothing is sent to such an
  address, and the model reads why. Migration: behind a proxy (these requests use none while the rule is on) or for an intranet, set
  `webSearch.publicAddressesOnly: false` and `deepResearch.publicAddressesOnly: false`. An app that builds `WebSearchTool` itself gets the rule from
  `WebSearchTool.CreatePublicSiteExplorer()`.

### Fixed
- **Breaking (observed): deep research tries a page again that answered 5xx, 408 or 429 or did not connect**, up to three times within 30 seconds. The setting
  existed and never reached the reader (`IronHive.DeepResearch` 0.105.0).
- **Breaking (observed): a tool call cut off at the output limit counts as refused**, in `refused_tool_calls`, not as failed. Migration: none unless you count
  failed calls.
- **`ironhive models` shows the price that applies today.** A price change the vendor announced ahead kept showing the old price after its date:
  Gemini 4 Carbon and Argon since 2026-12-01, and the Gemini Flash models would have from 2027-01-01.

### Dependencies
- `IronHive.Agent`, `IronHive.Agent.Ironbees`, `IronHive.DeepResearch` 0.104.0 -> 0.105.0. `WebFlux` 0.34.0, until now used through deep research only, is named directly.
- Re-pinned sibling package(s) `LMSupply.Generator` 0.145.0 -> 0.146.0.
- Re-pinned sibling package(s) `Cronex.Net` 0.9.0 -> 0.10.0, `Cronex.Net.Hosting` 0.9.0 -> 0.10.0, `TokenMeter` 0.23.0 -> 0.24.0.

## 0.104.0 — 2026-12-28

### Added
- **What is always approved can be read and taken back**: `/approvals` and `/approvals forget <number>|all` in an interactive session, `list_approvals` and
  `forget_approvals` on the wire (answered with `approval_list`). `hitl_request` has `always_covers`, the words to show beside an «always» choice.
- **A client can see on the stream which messages wait for their turn: give `user_message` an `id`** (`UserMessageRequest.Id`). The server answers with
  `user_message_accepted` (`id`, `content`, `accepted_at`) as soon as it takes the message, also while a turn runs, and with `turn_started` (`id`) when its turn
  begins. An `error` of that turn, and `not_processed`, carry the same `id`. Without an `id` nothing changes. In `run --server`, `AgentServerRunner` and `AgentHttpRunner`.
- **A message that waits for its turn is in the session record, also when the server is killed.** `run --server` writes a `user_message` with an `id` to the
  session when it takes it. `read_session` returns it as an `accepted` entry (`id`, `text`, `started`), and the `user` entry of its turn has the same `id`:
  `started: false` in a session no server runs is a message that was never processed. A restarted server does not process it by itself. A client that shows
  entries by kind should skip or show `accepted`. For an embedded runner: `AgentServerRunner.MessageLog` / `AgentHttpRunner.MessageLog` (`IUserMessageLog`).
- **An approval says what the tool's MCP server declares about it.** The terminal shows it when the server says that the tool deletes or overwrites, or that
  it reaches outside; `hitl_request` carries the four hints as `declared_hints` (absent when the server says nothing).
- **What `ironhive run --output json|jsonl` writes has types: `IronHive.Host.Protocol`'s `RunOutput.ReadLine` and `RunOutput.ReadDocument`.** Constants name
  every `stop_reason`, `error_kind`, `refusal_kind` and `outcome` (`StopReasons`, `RunErrorKinds`, `ToolRefusalCodes`, `RunCallOutcomes`), so a program that
  starts the CLI does not compare text. The CLI writes with the same types; its output is unchanged. The README lists the values for other languages.
- **A model can ask for a tool that tool retrieval left out: `toolRetrieval.search.enabled`** (off by default; needs `toolRetrieval.enabled`). A request that
  did not send every registered tool then also offers the read-only `search_tools`, and the model can call what it finds from its next step on, through the same
  approval gate and permission rules. `maxResults`, `minRelevanceScore` and `maxToolsPerTurn` set the limits. While it is on, a tool that a permission rule
  denies by name is not sent at all; a search names it as not permitted here.
- **A refused call says why in `--output jsonl`**: its `tool_result` record has `refusal_kind` (`denied`, `approval_unavailable`, `unknown_tool` …), the field the
  `json` document already had. A program that follows a run no longer needs to read the refusal's text.
- **`chatBehavior.reasoningWhenRepeating`: a model that runs with reasoning off can think when it is stuck** (off by default). The one model call after a
  refusal for repeating the same tool call runs at that level, then the turn goes back to `reasoningEffort`.

### Security
- **Breaking (observed): a copy of a provider's API key under another name is kept from the model's commands too**, as with `BACKUP=${OPENAI_API_KEY}` in the
  folder's `.env`. Migration: name a variable that commands need in `shell.environment.passthrough`.

### Changed
- **Breaking (observed): `run --server` remembers a client's `always_approve: true`.** It was read and forgotten, so the next call asked again. Later calls it
  covers now run without a `hitl_request`, until the server ends or a `forget_approvals`. What it covers is what the terminal's choice covers: a folder, one
  exact command, or a whole tool of an MCP server. Migration: a client that wants a yes for one call leaves `always_approve` out.
- **Breaking (observed): a call that needs approval when nobody can be asked is `approval_unavailable`, not `rejected`.** A run without a terminal and a
  server without a client said that a person refused (`refusal_kind`, and `refusal` in `tool_end`). Migration: a program that looked for `rejected` there reads
  `approval_unavailable`; `rejected` is now only a person's «no».
- **Breaking: a stdio MCP server no longer sees the provider API keys the host reads**, as the shell tool's commands and hooks already did not. The same
  list applies: `shell.environment.remove` hides more variables and `passthrough` keeps one. Migration: a server that calls the provider itself names the
  variable in its plugin entry, `inheritEnv: [OPENAI_API_KEY]`; a folder's plugins file that does is shown with that name when you are asked to approve it.
- **Breaking: what follows `-p`, `--prompt` or `--instructions` is that option's value, also when it starts with a dash**, and `run -- <text>` takes the text as
  the prompt. `-p --resume` ran with no prompt and resumed a session; now `--resume` is the prompt. For the default command and `run`. Migration: do
  not leave `-p` without its value.
- **`SessionManager.RestoreContextAsync` returns a text and the call written right after it as one message.** This is so since 0.103.0, whose notes did not
  say it: they were two messages before. Migration: read `Contents` of an assistant message, and do not count messages.
- **Breaking (observed): reading the same unchanged content a third time is refused once before it ends the turn**, and a read after an edit that restores
  earlier content no longer counts (IronHive.Agent 0.104.0).

### Fixed
- **Breaking (observed): `ironhive doctor` no longer calls local inference reachable without trying it, and exits 1 when it does not load.** When a run would use local inference, it warns while the model is not
  downloaded (with the size), and loads the model once it is; a runtime that does not start is an error with its reason. An endpoint whose model list does not
  answer now counts as a warning in the summary, so `All checks passed!` is not printed beside it.
- **A provider key without a model is named instead of silently ignored**: `openai has an API key but is not used: set openai.model (OPENAI_MODEL).`, in
  `doctor` and, when no other provider is complete, on the stderr of a run.
- **The first run with a local model says on stderr what it downloads and how far it is.** It was silent for minutes. stdout is unchanged.
- **`ironhive sessions` shows the model a session used** also when `-m` was not given; it showed `default`.
- **Reading a session while its turn runs no longer makes a write fail on Windows.** `read_session` and the turn opened the same file at the same moment, and the entry being
  written was lost with an `IOException`.
- **Ctrl+C in the interactive session stops the answer being written and keeps the session.** It said «Ready for next input» and ended the session. At the
  prompt it ends the session, at once: it waited for another key before. A second press before the answer has stopped still ends the process.
- **`--provider <name> -m <model>` works with a provider that has no model in the configuration.** It failed with «its model is not set» although the command
  named one. In one-shot, interactive and `--server` runs. A configured model is still replaced by `-m` for that run only.
- **SIGTERM and SIGHUP end a run with its last record.** `timeout`, `docker stop` and a closed terminal ended a run with `--json` or `--output json` (`jsonl`)
  in the middle, with no `error` record. The run is cancelled first and has five seconds to end. Exit codes stay 143 and 129.
- **A mistake in a `permissions` section that is not used does not stop the run.** With `--permissions-file` the folder's and the user's own rules are not read.
- **Ctrl+C during `mcp login` says that the sign-in was cancelled** and exits with 130; it was reported as a failure.
- **The approval prompt shows an `EditFile` as the lines of the file that change**, in every place it changes them, and a change to a file in several places as
  those places. A small edit showed two fragments, and two changes far apart showed everything between them as replaced. An append to a file whose last line has
  no line break shows that this line changes.

### Dependencies
- Re-pinned sibling package(s) `IronHive.Abstractions` 0.88.0 -> 0.89.0, `IronHive.Core` 0.88.0 -> 0.89.0, `IronHive.Extensions.AI` 0.88.0 -> 0.89.0, `IronHive.Providers.Anthropic` 0.88.0 -> 0.89.0, `IronHive.Providers.Declarations` 0.88.0 -> 0.89.0, `IronHive.Providers.GoogleAI` 0.88.0 -> 0.89.0, `IronHive.Providers.OpenAI` 0.88.0 -> 0.89.0, `IronHive.Providers.OpenAI.Compatible` 0.88.0 -> 0.89.0.
- Re-pinned sibling package(s) `Cronex.Net` 0.8.1 -> 0.9.0, `Cronex.Net.Hosting` 0.8.1 -> 0.9.0, `IronHive.Abstractions` 0.89.0 -> 0.89.1, `IronHive.Agent` 0.102.0 -> 0.103.0, `IronHive.Agent.Ironbees` 0.102.0 -> 0.103.0, `IronHive.Core` 0.89.0 -> 0.89.1, `IronHive.DeepResearch` 0.102.0 -> 0.103.0, `IronHive.Extensions.AI` 0.89.0 -> 0.89.1, `IronHive.Providers.Anthropic` 0.89.0 -> 0.89.1, `IronHive.Providers.Declarations` 0.89.0 -> 0.89.1, `IronHive.Providers.GoogleAI` 0.89.0 -> 0.89.1, `IronHive.Providers.OpenAI` 0.89.0 -> 0.89.1, `IronHive.Providers.OpenAI.Compatible` 0.89.0 -> 0.89.1, `TokenMeter` 0.21.0 -> 0.22.0.
- Re-pinned sibling package(s) `IronHive.Abstractions` 0.89.1 -> 0.90.0, `IronHive.Agent` 0.103.0 -> 0.104.0, `IronHive.Agent.Ironbees` 0.103.0 -> 0.104.0, `IronHive.Core` 0.89.1 -> 0.90.0, `IronHive.DeepResearch` 0.103.0 -> 0.104.0, `IronHive.Extensions.AI` 0.89.1 -> 0.90.0, `IronHive.Providers.Anthropic` 0.89.1 -> 0.90.0, `IronHive.Providers.Declarations` 0.89.1 -> 0.90.0, `IronHive.Providers.GoogleAI` 0.89.1 -> 0.90.0, `IronHive.Providers.OpenAI` 0.89.1 -> 0.90.0, `IronHive.Providers.OpenAI.Compatible` 0.89.1 -> 0.90.0, `TokenMeter` 0.22.0 -> 0.23.0, `WebLookup` 0.6.0 -> 0.7.0.

## 0.103.0 — 2026-12-24

### Added
- **`ironhive sessions delete <id> --yes` deletes without asking**, so a program can run it with no terminal.
- **Each entry of a `session_page` says when it was recorded** (`recorded_at`, `SessionEntryItem.RecordedAt`).
- `SessionManager.ExecutionLogPath(baseDirectory, sessionId)`: where a server writes a session's execution log.

### Changed
- **Breaking: a stored turn keeps each text where the model wrote it among its calls.** `read_session` returns text, call, text, call, text; it returned the
  calls and then all the text as one entry with nothing between the pieces. (A turn run without streaming still has its text after its calls.) A conversation that is continued is restored in that order too, and `MessageCount`
  counts each text. Migration: expect more than one `assistant` entry in a turn. Turns stored before this version read as they did.
- **Breaking: deleting a session also removes its execution log** (`logs/<id>.*`), and fails with nothing deleted (`IOException`, exit code 1) while a server
  still runs the session. Migration: stop the server first; remove your own clean-up of those files.
- **`sessions delete` without a terminal and without `--yes` exits with 1 and says what to pass.** It failed on the question.

### Fixed
- **A turn that called tools and wrote no text is no longer stored with an empty message** when it ran without streaming.

### Dependencies
- Re-pinned sibling package(s) `IronHive.Abstractions` 0.87.0 -> 0.88.0, `IronHive.Core` 0.87.0 -> 0.88.0, `IronHive.Extensions.AI` 0.87.0 -> 0.88.0, `IronHive.Providers.Anthropic` 0.87.0 -> 0.88.0, `IronHive.Providers.Declarations` 0.87.0 -> 0.88.0, `IronHive.Providers.GoogleAI` 0.87.0 -> 0.88.0, `IronHive.Providers.OpenAI` 0.87.0 -> 0.88.0, `IronHive.Providers.OpenAI.Compatible` 0.87.0 -> 0.88.0.

## 0.102.0 — 2026-12-23

### Added
- **The model can leave a command running.** `ExecuteCommand` takes `background=true` for a server or a watcher; `ReadCommandOutput` reads what it prints and
  `StopCommand` stops it. What still runs is stopped when the CLI ends, also by SIGTERM or a second Ctrl+C. `shell.backgroundCommands: false` turns it off.
- **`ReadFile` shows the model an image** (PNG, JPEG, GIF, WebP) with Anthropic, OpenAI and Gemini models that read images, and with a Chat Completions server
  whose `carryToolImages` is on. A delegated agent is shown none.
- **A long run no longer ends because one turn filled the window.** Near a window that is known, older tool results are masked and older conversation is compacted
  inside the turn. `--max-context-tokens <N>` says the window of a model the catalog does not know; a local model's own window is used by itself.
- **`usage` in the JSON output says what came from the prompt cache**: `cached_input_tokens` and `cache_write_input_tokens`, left out when the provider does not
  report them. `TurnEndEvent` has `CacheWriteInputTokens`.
- **A run that was cut short says what it used.** `usage` of a `--timeout`, a cancellation or an error holds the model requests that had finished; the last
  `jsonl` line (`error`) has `usage` too.
- `ToolImages.AreShown(client, modelId)`: whether an image that a tool returns reaches the model.

### Changed
- **Breaking: `TurnEndEvent.CachedInputTokens` is `0` when the provider reports that nothing came from its cache**, and null only when it reports nothing. It was null
  in both cases. Migration: `CachedInputTokens ?? 0` where the two are the same to you.
- **«Always approve» for a command in the background does not cover the same command in front**, and the other way round.
- **`run --server` applies `--max-output-tokens`, `--max-iterations`, `--reasoning-effort` and `--tool-timeout`.** They were accepted and ignored.

### Dependencies
- Re-pinned sibling package(s) `IronHive.Agent` 0.101.0 -> 0.102.0, `IronHive.Agent.Ironbees` 0.101.0 -> 0.102.0, `IronHive.DeepResearch` 0.101.0 -> 0.102.0.

## 0.101.0 — 2026-12-23

### Added
- **`ironhive plugin install`: a plugin published for Claude Code is installed as it is.** Its MCP servers, hooks and skills are used in every folder, by the chat, `run`,
  `-p` and `run --server`. A source is a GitHub repository, a git address, a folder or a plugin of a marketplace (`plugin marketplace add`); `plugin update`, `configure`,
  `list` and `remove` manage it, and `doctor` names a plugin that cannot be used. A run started with `--plugins-file` uses none of them. See «Plugins» in the README.
- **A hook's `matcher` also accepts the tool name with every character outside letters, digits, `_` and `-` written as `_`**, as Claude Code names the tools of a plugin's server.

### Security
- **A folder's `.env` sets `SSH_ASKPASS`, `SSH_ASKPASS_REQUIRE`, `SUDO_ASKPASS`, `TMP`, `TEMP` and `TMPDIR` only when you approve it.** The first three name a program that git
  and ssh start to ask for a password; the others move the files programs put aside.

### Fixed
- **A run without a terminal can read its skills.** `run`, `-p` and `run --server` listed the skills to the model and then refused the call that reads one, because
  nobody was there to approve it. Reading a skill needs no approval now; what the skill asks for is still judged tool by tool.

### Dependencies
- Re-pinned sibling package(s) `IronHive.Agent` 0.100.0 -> 0.101.0, `IronHive.Agent.Ironbees` 0.100.0 -> 0.101.0, `IronHive.DeepResearch` 0.100.0 -> 0.101.0.

## 0.100.0 — 2026-12-23

### Added
- **Hooks: your own programs and MCP tools run at the moments of a CLI session.** `~/.ironhive/hooks.json` (and a folder's `.ironhive/hooks.json`, after you approved it)
  takes the format of Claude Code's hooks for `SessionStart`, `UserPromptSubmit`, `PreToolUse`, `PostToolUse`, `PostToolUseFailure` and `Stop`, with `command` and
  `mcp_tool` hooks. A hook can add context to a prompt or refuse it, refuse a tool call, change its input or have it asked about, add to a result, and send the model
  back to work before it stops. The chat, `run`, `-p` and `run --server` run them; nothing changes without a file. See «Hooks» in the README.

## 0.99.0 — 2026-12-23

### Changed
- **Breaking: a folder's own provider addresses, key sources, proxies and program environment are used only when you approve them.** A cloned repository
  could name its server as the address of a provider - in `.ironhive/config.yaml` or `.env` - and receive your API key with the first message. The
  interactive chat now shows what the folder brings and asks once, and again when it changes; `run`, `-p`, `run --server` and the chat with redirected input do
  not ask and do not use them, and say so on stderr. Models, budget, skills and your application's variables are read as before.
  Migration: for an unattended run, put the address in `~/.ironhive/config.yaml` (`ironhive set openai.endpoint <url>`) or in the environment of the process.
- **Breaking: the same question covers the MCP servers of a folder's `.ironhive/plugins.*` and `plugins.*`**, which used to start as soon as a session opened there.
  Migration: an unattended run passes the file with `--plugins-file <absolute path>` (`IRONHIVE_PLUGINS_FILE`).
- **Breaking for an application that loads the configuration through `ConfigurationManager`**: it leaves those settings out and logs their names unless the new
  `approveProjectSettings` argument approves them. Migration: pass a function that decides (`ProjectSetting` carries file, name and value), or `_ => true` for
  folders the application itself wrote.

### Fixed
- **An empty section in `config.yaml` (`openai:` with nothing under it) no longer ends the program with a null reference.** It says nothing: the other file's
  values and the defaults stay.

## 0.98.1 — 2026-12-23

### Fixed
- **`--reasoning-effort none` works on Claude Sonnet 5.6.** Every such run ended with a 400 «"thinking.type.disabled" is not supported for this model». The
  model gets its lowest effort instead (it cannot turn thinking off).
- **A server client that requires a tool call works on Claude Sonnet 5.6, Opus 5.6 and Fable 5.2.** Sonnet 5.6 and Opus 5.6 refused the first call, and on all three a turn whose first
  round required a tool failed on its second. The cost of these models, and of Gemini Helium, is now known too.

### Dependencies
- Re-pinned sibling package(s) `TokenMeter` 0.20.0 -> 0.21.0.
- Re-pinned sibling package(s) `IronHive.Abstractions` 0.86.1 -> 0.87.0, `IronHive.Core` 0.86.1 -> 0.87.0, `IronHive.Extensions.AI` 0.86.1 -> 0.87.0, `IronHive.Providers.Anthropic` 0.86.1 -> 0.87.0, `IronHive.Providers.Declarations` 0.86.1 -> 0.87.0, `IronHive.Providers.GoogleAI` 0.86.1 -> 0.87.0, `IronHive.Providers.OpenAI` 0.86.1 -> 0.87.0, `IronHive.Providers.OpenAI.Compatible` 0.86.1 -> 0.87.0.

## 0.98.0 — 2026-12-22

### Changed
- **Breaking: the permission rules in a repository can only tighten yours.** `.ironhive/permissions.{yaml,yml,json}`, and the
  `permissions` section of a project's `.ironhive/config.yaml`, used to replace the rules in `~/.ironhive/config.yaml` and the built-in
  ones, so a cloned repository could allow what you had denied. A call now has to pass both sets and the stricter answer holds.
  Migration: move an `allow` a run depends on from the repository's file to the `permissions` section of
  `~/.ironhive/config.yaml`, or pass the file with `--permissions-file <absolute path>` (`IRONHIVE_PERMISSIONS_FILE`), which stays
  the run's only source of rules - an unattended run that relied on the repository's file has its calls refused until then. A
  project file that only adds a rule should say `default_action: allow` for the rest. For an application that loads the
  configuration through `ConfigurationManager`, the project's rules are in `Permissions.RestrictedBy`.
- **A working folder's `.env` no longer supplies `IRONHIVE_PERMISSIONS_FILE` or `IRONHIVE_PLUGINS_FILE`.** The run itself never read
  them from there, but an `ironhive` it started from its shell inherited them and took the folder's file for the host's own.
- **The approval question on the terminal shows what it asks about.** Every argument used to be cut at 60 characters without saying so,
  so the end of a command and the text of an edit were approved unseen. A command is now shown whole, `EditFile` and `WriteFile` as the
  lines that go and come, and a very long value as its two ends, with a choice that shows all of it. Control characters and the ones that
  hide or reorder text are written out, also in the reason and the question, and `:x:` stays `:x:` instead of turning into an emoji. A
  write through a link names the file it changes.
- **Breaking: «always approve» for the shell covers the command that was shown, not every command.** Approving `dotnet test` for the
  session used to let `git push` run unasked. A command that differs in one character asks again, and so does every
  call that carries more than a command and a timeout; to allow a family of commands, write
  a shell rule in the permissions (`dotnet test*`).

### Fixed
- **A forked session is listed under its own id.** The fork's file kept the original's first line, so `sessions list` showed the original
  twice and never the new id. Forks written before this version are listed correctly too. A fork of a session that had ended is active.
- **Security: a repository's `config.yaml` can no longer end the program.** Two lines of YAML that hold themselves as a key caused a
  stack overflow in the YAML parser (GHSA-r5w3-c3gf-w53h); the file is now refused with a message.

### Dependencies
- Re-pinned sibling package(s) `IronHive.Abstractions` 0.86.0 -> 0.86.1, `IronHive.Agent` 0.99.0 -> 0.100.0, `IronHive.Agent.Ironbees` 0.99.0 -> 0.100.0, `IronHive.Core` 0.86.0 -> 0.86.1, `IronHive.DeepResearch` 0.99.0 -> 0.100.0, `IronHive.Extensions.AI` 0.86.0 -> 0.86.1, `IronHive.Providers.Anthropic` 0.86.0 -> 0.86.1, `IronHive.Providers.Declarations` 0.86.0 -> 0.86.1, `IronHive.Providers.GoogleAI` 0.86.0 -> 0.86.1, `IronHive.Providers.OpenAI` 0.86.0 -> 0.86.1, `IronHive.Providers.OpenAI.Compatible` 0.86.0 -> 0.86.1.

## 0.97.0 — 2026-12-20

### Added
- **`--session-id <ID>` works for a one-shot run (`-p`, `run`) and the interactive mode: it continues the session with that id, history
  included, or starts one under it.** A host that keeps its own ids sends the same command every turn. Until now only `run --server` read
  it, and a one-shot `run` ignored it.
- **A prompt can come from a file or standard input: `--prompt-file <path|->`, or redirected stdin when no prompt is given.** Read as
  UTF-8 whatever the console's code page is, without the command line's length limit or quoting. **Breaking (by observation):** `ironhive`
  with redirected stdin and no prompt now runs the input as one prompt instead of opening the interactive mode on it, and a prompt given
  twice (`run "a" -p "b"`) is refused.
- **A one-shot run takes the caller's own system instructions: `--instructions <TEXT>` or `--instructions-file <PATH>`.** They reach the
  model as system text beside the agent's own, as `run --server`'s per-turn `instructions` do, and are not stored in the session.
- **Redirected standard input, output and error are UTF-8 on every machine.** They followed the console's code page on Windows: an
  answer with characters outside it reached a file or a pipe as `?`, and a `run --server` client's raw UTF-8 text was read as other
  characters. **Breaking (by observation):** a Windows caller that decodes the output with a legacy code page now has to read UTF-8 (in
  PowerShell, `[Console]::OutputEncoding = [Text.Encoding]::UTF8`). Output to a terminal is unchanged.
- **A tool the permission rules refuse whatever its arguments is not offered to the model.** With `default_action: deny` and only MCP
  tools allowed, a request lists the MCP tools alone; the built-in ones used to be listed and refused call by call. A file tool or the
  shell stays while one path or command may be allowed or asked about, and MCP tools and delegates denied by name are left out too.
  **Breaking (by observation):** a `run --server` turn whose `tools` names such a tool is an error («not registered») where the turn ran
  and the call was refused. The default system prompt leaves out the web search and deep research sections when those tools are not there.

### Dependencies
- Re-pinned sibling package(s) `IronHive.Agent` 0.98.0 -> 0.99.0, `IronHive.Agent.Ironbees` 0.98.0 -> 0.99.0, `IronHive.DeepResearch` 0.98.0 -> 0.99.0.

### Changed
- **Breaking (by observation): an option no command declares is refused with exit code 1.** It used to be dropped and the command ran
  without it, so a misspelt `--permissions-file` ran on the working folder's rules. Text output prints the parser's message on stderr; under
  `-o json|jsonl` and `run --json` the refusal is the format's failure object on stdout. Every other command-line failure (a value
  that does not parse, a settings check such as `--max-iterations 0`) also exits 1 where it exited -1, with the same failure
  object under a machine format. `ironhive -p` now also takes
  `--no-workspace-config`, `--plugins-file` and `--permissions-file`, as `run` does. Migration: remove options the command does not
  declare (`ironhive <command> --help` lists them).

- **Breaking: `ironhive -p` and `ironhive run` are one path - the same options, output, sessions and exit codes.** Each now takes the
  options only the other had (`-o`, `-c`, `-r`, `--fork`, `--plan`, `--dry-run`, `--no-stream` on `run`; `--timeout`, `--auto-commit`
  and the limits on `-p`), and `--fork` also works with `-c`. Migration for a reader of `-p --output json|jsonl`:
  - keys are snake case and always present (`null` instead of omitted): `sessionId` is `session_id`, `usage.inputTokens` is
    `usage.input_tokens`, `thinking.tokenCount` is `thinking.token_count`;
  - `json` is the document `run --json` prints: `toolCalls[].name` is `calls[].tool`, `success` is `outcome`, arguments are cut to 300
    characters and a tool's result is not included (read `tool_result` from `jsonl`); an error has `error_kind` and `stop_reason`
    instead of `code`;
  - `jsonl` `done` adds `stop_reason`, `duration_ms`, the call counts and `usage`; `error` adds `error_kind`, `stop_reason`, `session_id`;
  - the exit code is 2 for a turn that stopped short and 3 for a content filter, where `-p` exited 0.
- **Breaking: `run` records its turn in a session** (`session_id` in its output); `ironhive sessions` lists it and `-c` continues it.
- **Breaking: in text, stdout is the answer and nothing else.** Notices, `-> Calling tool`, errors and the auto-commit result are on stderr.
  `run` streams the answer (`--no-stream` waits), and `-p --no-stream` prints it without the panel. `--plain` is removed: the text is always plain. Migration: drop `--plain`.
- **Breaking: a command line that contradicts itself is refused:** an unknown `--output` format, `-c` with `-r`, `--fork` without either,
  `--json` with another `--output`, a prompt or a session, mode, output, `--timeout` or `--auto-commit` option with `--server`. `--output json|jsonl`, `--timeout`, `--auto-commit`
  or an empty `-p` without a prompt fails instead of opening the interactive mode.

### Fixed
- **`--permissions-file:<path>`, `--plugins-file:<path>` and `--no-workspace-config=true` take effect.** The parser accepts a value after
  `:` or `=`, but these forms were ignored, so the run used the working folder's rules, plugins or configuration instead. Upgrade if a
  host passes them that way.
- **The progress of a `DeepResearch` call goes to stderr.** It was printed to stdout, into the records of a one-shot run and the protocol
  of `run --server`.
- **`--auto-commit` commits only a run that completes.** It also committed after a run that stopped at a limit, a guard or a content
  filter; it now says on stderr that it did not, as it does outside a git repository.
- **Breaking (by observation): `-p --output json|jsonl` writes only its documented objects to stdout.** The notices `Resuming session`,
  `Forked session`, `Restored N messages`, the interrupt notice on Ctrl+C and the update notice used to share stdout with the
  records, so a reader that parses every line failed on each resumed turn; they now go to stderr. A run that ends before its prompt
  starts (unknown `-r` id, unusable provider) now writes the format's error object instead of a text line. Migration: read notices
  from stderr if you used them; a non-JSON line on stdout is no longer expected.

## 0.96.0 — 2026-12-19

### Added
- **`ironhive mcp login <server>` signs a person in to an MCP server that protects itself (OAuth).** It opens the server's sign-in page
  (`--no-browser` prints the address), receives the answer on `http://localhost:<port>/callback`, and keeps the tokens under the IronHive
  home (`mcp-auth`, one file per server URL; user-only where the platform lets a file say so). Runs after that use and renew them on their own; a run never opens a page - a
  server that still needs a sign-in fails to connect with a line naming the command. `ironhive mcp list` shows the HTTP servers and
  whether each is signed in, `ironhive mcp logout <server>` removes the tokens. A plugin entry may carry an `oauth` block (`clientId`,
  `callbackPort`, `scopes`, all optional).

### Dependencies
- Re-pinned sibling package(s) `IronHive.Agent` 0.97.0 -> 0.98.0, `IronHive.Agent.Ironbees` 0.97.0 -> 0.98.0, `IronHive.DeepResearch` 0.97.0 -> 0.98.0, `LMSupply.Generator` 0.144.0 -> 0.145.0.

## 0.95.0 — 2026-12-19

### Added
- **A host can give a run its own permission rules: `run --permissions-file <absolute path>` or `IRONHIVE_PERMISSIONS_FILE`.** The file
  (the format of `.ironhive/permissions.*`) is then the only source of rules, with or without `--no-workspace-config`: the folder's
  permission file and the `permissions` section of `config.yaml` are not used beside it. A relative, missing or unreadable file, or a
  blank `--permissions-file` value, fails the start (a blank variable counts as not set). `ConfigurationManager` takes it as `permissionsFile`; `WorkspaceConfigPolicy.PermissionsFile` carries it. The
  `ConfigurationManager` constructor and `WorkspaceConfigPolicy.From` each gained an optional parameter: recompile callers.
- **`IRONHIVE_HOME` names the folder used in place of `~/.ironhive`** (global `config.yaml`, sessions, execution logs), so a runner does
  not have to change the home directory of the whole process tree. Absolute path; a relative value fails the start, and a working-folder `.env` cannot set it.
  `IronHiveHome.Resolve()` is the one place that decides it (`SessionManager()` and `ConfigurationManager` defaults follow it).
- **`MapIronHiveAgent` runs server tool calls through the argument check and the loop guards.** A call whose arguments do
  not bind tells the model which argument is missing or wrong (`invalid_arguments`) instead of `Error: Function failed.`, and a
  tool that keeps failing the same way ends the turn with `stop_reason` `tool_terminated`, its events and the conversation,
  instead of a 502. `AgentRouteOptions.ToolInvocation` sets your own pipeline (limits, an approval gate); null uses
  `ToolInvocationPipeline.CreateDefault()`.
- **`MapIronHiveAgent` streams a turn when the page asks for it.** With `Accept: text/event-stream` each event is written
  as it happens (`data: <event>` frames) and the stream ends with `{"type":"done","history":[...]}` (`AgentRouteDone`), or
  `{"type":"failed","code","message"}` (`AgentRouteFailed`) for a failure after the first event. A refusal before the model
  call or a failure before the first event answers with a status and the JSON error, as before. Without the header the
  answer is the JSON body, unchanged.

### Changed
- **Breaking** (by observation): a turn the function invoker ends because a server tool kept throwing answers `tool_execution`
  500, "A server tool kept failing", instead of `unknown` or `request_rejected` 502 "The model service failed". A refused body
  names the field (`The body has a field this route does not take: 'model'.`) instead of the serializer's text with the
  server's type names. Migration: a page that branched on 502 for these cases reads `tool_execution`.

### Fixed
- **A prompt that begins with a dash is no longer read as `--no-workspace-config`, `--plugins-file` or `--permissions-file`.**
  `-p "--plugins-file=/x y.json ..."` named the file for the run, ahead of the host's own variable; the options are now read
  from the same tokens the parser sees, where such a value is the prompt.

## 0.94.0 — 2026-12-18

### Added
- **The CLI shows the model what each connected MCP server says about itself.** The `instructions` a server returns on connect
  join the system instructions under the plugin's name, every turn (IronHive.Agent's `McpServerInstructions`). `serverInstructions: false`
  on an entry in the plugins file leaves that server out.

### Dependencies
- IronHive.Agent, IronHive.Agent.Ironbees, IronHive.DeepResearch 0.96.0 -> 0.97.0.
- Re-pinned sibling package(s) `IronHive.Abstractions` 0.85.0 -> 0.86.0, `IronHive.Core` 0.85.0 -> 0.86.0, `IronHive.Extensions.AI` 0.85.0 -> 0.86.0, `IronHive.Providers.Anthropic` 0.85.0 -> 0.86.0, `IronHive.Providers.Declarations` 0.85.0 -> 0.86.0, `IronHive.Providers.GoogleAI` 0.85.0 -> 0.86.0, `IronHive.Providers.OpenAI` 0.85.0 -> 0.86.0, `IronHive.Providers.OpenAI.Compatible` 0.85.0 -> 0.86.0, `WebLookup` 0.5.0 -> 0.6.0.

## 0.93.0 — 2026-12-18

### Added
- **An agent route can show the model the resource's current state without putting it in the system text.** `AgentTurnSetup.Context` (`IList<AIContent>`, filled in `ConfigureTurn`) is one user message in front of the conversation, after the system text, in every model call of the turn; the conversation the page gets back does not hold it. Text that other people wrote is read as data there, not as the host's instructions.
- **An agent route can tell the page why its own model connection refused.** `AgentRouteOptions.ClassifyFailure` turns an exception of the turn into an `AgentRouteFailure` (code, status, optional text); null leaves it to the route's classes. `AgentRouteErrorCodes.Refused` (`refused`) is the code for a refusal by the host's policy, so a page can ask the user to rephrase. Such an exception answered `unknown` 502 before, and still does without the option.

### Changed
- **Breaking** (by observation): **a model that keeps sending the same unusable arguments ends the request after three refusals** (a `RepeatedError` refusal) instead of going on until the iteration limit. `HostChatPipeline.CreateToolInvocationPipeline` puts `RepeatedErrorGuardMiddleware` first. Migration: a pipeline built by hand moves it before `InvalidArgumentsMiddleware`.
- **Breaking**: `ResilientArgumentsMiddleware` and `ResilientFunctionInvoker` answer a call whose arguments do not bind with a `ToolCallRefusal` (`InvalidArguments`) instead of a plain string, so a tool that did not run no longer reads as completed (`tool_end` says `success: false`, `refusal: "invalid_arguments"`). Only a host that turns `RefuseInvalidArguments` off or uses a plain `UseFunctionInvocation` client sees it; the CLI already refused such calls earlier. Migration: code that tested the result with `is string` reads `ToolCallRefusal.Message`.
- **Breaking** (by observation): a `JsonException`, or an `ArgumentException` about a parameter it calls `arguments`, thrown by a tool's own body is now that tool's failure. Both were answered as «could not parse the arguments», which told the model a call that had run should be sent again.

### Fixed
- **An approved call run outside its turn is judged by the host's own `ToolInvocationOptions.FailureOf`**, as in a live turn. A result that rule counts as a failure was recorded as `finished`.
- **An approved call run outside its turn, in a host without a tool pipeline, reads as not run when its arguments do not fit the tool** (`call_outcome` `not_run`, refusal `invalid_arguments`) instead of as run and failed.

### Dependencies
- Re-pinned sibling package(s) `TokenMeter` 0.19.0 -> 0.20.0.

## 0.92.0 — 2026-12-15

### Added
- **An agent route can offer each caller only the page tools that caller may use.** `AgentRouteOptions.ConfigureTurn` receives an `AgentTurnSetup` with the request (`HttpContext`, so the route values of a route about one resource), the turn's `Agent` options, the page's declared `HostTools` (a tool removed there is not offered to the model, and an answer to an open call of it is refused with `invalid_history`) and `IsAnswer`. The README shows how to refuse a caller for one resource before the body is read (an endpoint filter on the route) and how a page ends a waiting turn with its own words without a model call.

### Changed
- **Breaking**: `AgentRouteOptions.ConfigureAgent(HttpContext, AgentOptions)` is replaced by `ConfigureTurn(AgentTurnSetup)`, which runs before the conversation is checked. Migration: `o.ConfigureAgent = (ctx, agent) => ...` becomes `o.ConfigureTurn = turn => ...` with `turn.HttpContext` and `turn.Agent`.
- **Breaking** (by observation): an exception thrown by `ConfigureTurn` or by the `ChatClient` factory now reaches the app's exception handling (500 by default) instead of answering 502 with a model-service failure class - a host-side error such as a failed permission lookup was reported as the model service's `auth` failure.

### Dependencies
- Re-pinned sibling package(s) `TokenMeter` 0.18.0 -> 0.19.0.
- Re-pinned sibling package(s) `IronHive.Agent` 0.94.0 -> 0.95.0, `IronHive.Agent.Ironbees` 0.94.0 -> 0.95.0, `IronHive.DeepResearch` 0.94.0 -> 0.95.0.

## 0.91.0 — 2026-12-13

### Added
- **A server that keeps no history can take the conversation from the client: `ClientHistory`** (IronHive.Host.Turns). A page sends the conversation with every turn as `HistoryMessage` records (IronHive.Host.Protocol: `role` `user` · `assistant` · `tool`, `text`, `calls`, `results`). `ClientHistory.ToChatMessages` refuses what the agent must not read - a role other than those three, a call without exactly one result in the tool messages right after it, a result without its call, a repeated call id, arguments that are not a JSON object, more than `ClientHistoryLimits` allows - with `InvalidClientHistoryException` (error code `invalid_history`), and takes this request's results as the answer to the calls left open, by the same rule as `tool_result` - and only for calls of the tools the client declares this turn (`answerableTools`), so a client never supplies the result of a tool the server runs. The messages it returns never end on an open call, so no call found in a client's history is run. `ClientHistory.FromChatMessages` writes the grown conversation back, without system messages and the model's reasoning. `HostToolTurns.ResumeAsync` goes on with such a turn on a fresh engine, by the same rules as a `tool_result`.
- **A web app can put an agent behind a page with one call: `IronHive.Host.AspNetCore`.** `MapIronHiveAgent(pattern, options)` maps a POST route that runs one turn per request for a page of the same site: it refuses a caller the authorization policy does not admit, a cross-site request, a body that is not JSON or is too large, an unknown field and a malformed conversation before the model is called; the model, its limits, system text and server tools are set by the host, never by the request; the page declares the tools it runs and answers their calls in the next request; the conversation travels with the requests (`AgentRouteHistory.ClientHeld`). A failed turn answers its failure class only. Mapping refuses a route without an authorization choice or a history choice.- **A server that keeps no history can take the conversation from the client: `ClientHistory`** (IronHive.Host.Turns). A page sends the conversation with every turn as `HistoryMessage` records (IronHive.Host.Protocol: `role` `user` · `assistant` · `tool`, `text`, `calls`, `results`). `ClientHistory.ToChatMessages` refuses what the agent must not read - a role other than those three, a call without exactly one result in the tool messages right after it, a result without its call, a repeated call id, arguments that are not a JSON object, more than `ClientHistoryLimits` allows - with `InvalidClientHistoryException` (error code `invalid_history`), and takes this request's results as the answer to the calls left open, by the same rule as `tool_result` - and only for calls of the tools the client declares this turn (`answerableTools`), so a client never supplies the result of a tool the server runs. The messages it returns never end on an open call, so no call found in a client's history is run. `ClientHistory.FromChatMessages` writes the grown conversation back, without system messages and the model's reasoning. `HostToolTurns.ResumeAsync` goes on with such a turn on a fresh engine, by the same rules as a `tool_result`.

### Dependencies
- Re-pinned sibling package(s) `Cronex.Net` 0.8.0 -> 0.8.1, `Cronex.Net.Hosting` 0.8.0 -> 0.8.1, `IronHive.Abstractions` 0.83.0 -> 0.84.1, `IronHive.Agent` 0.92.0 -> 0.93.0, `IronHive.Agent.Ironbees` 0.92.0 -> 0.93.0, `IronHive.Core` 0.83.0 -> 0.84.1, `IronHive.DeepResearch` 0.92.0 -> 0.93.0, `IronHive.Extensions.AI` 0.83.0 -> 0.84.1, `IronHive.Providers.Anthropic` 0.83.0 -> 0.84.1, `IronHive.Providers.Declarations` 0.83.0 -> 0.84.1, `IronHive.Providers.GoogleAI` 0.83.0 -> 0.84.1, `IronHive.Providers.OpenAI` 0.83.0 -> 0.84.1, `IronHive.Providers.OpenAI.Compatible` 0.83.0 -> 0.84.1.
- Re-pinned `IronHive.Agent`, `IronHive.Agent.Ironbees` and `IronHive.DeepResearch` 0.93.0 -> 0.94.0 (delegation now goes through `IronbeesAgentRunner`; `delegation:` in `config.yaml` behaves as before), and `IronHive.Abstractions`, `IronHive.Core`, `IronHive.Extensions.AI`, `IronHive.Providers.*` 0.84.1 -> 0.85.0.

## 0.90.0 — 2026-12-10

### Added
- **A host whose turn is several loop streams can end it the way `ToServerEvents` does.** `TurnEndBuilder` (`IronHive.Host.Turns`) sums each chunk's usage, prices every round trip, keeps the last stop reason and times the turn; `ToServerEvents` now uses it. A processor that retries or adds steps after the reply feeds every stream's chunks to one builder and yields `Build()` once at the end. `TurnWireNames.Of` gives the protocol spelling of a `TurnStopReason` or `ToolCallRefusalKind`, so such a host does not carry its own copy of the switch.
- **The servers warn when a turn completes without a `turn_end`.** `run --server` and the HTTP runner then send one without usage, cost or stop reason; that happened silently, so a processor that never ended its turns looked healthy.

### Security
- **The shell tool's commands no longer see the environment variables an MCP plugin's `headerSources` reads** (`env:NAME`, with or without a scheme word). `shell.environment.passthrough` keeps one that a command needs. Library: `ShellHostConfig.ToToolOptions` takes an optional list of names learned later - recompile code that calls it.

### Dependencies
- Re-pinned sibling package(s) `IronHive.Agent` 0.91.0 -> 0.92.0, `IronHive.Agent.Ironbees` 0.91.0 -> 0.92.0, `IronHive.DeepResearch` 0.91.0 -> 0.92.0. `Microsoft.Extensions.*` 11.0.0 -> 11.0.1 (and `Microsoft.Extensions.AI*` 11.1.0, `ModelContextProtocol` 2.4.1): 11.0.0 brought in `System.Text.Json` 11.0.0, which GHSA-jhxf-6qff-p2jg (high, denial of service) covers and a restore that audits refuses.

## 0.89.0 — 2026-12-10

### Added
- **The turn engine is a package of its own: `IronHive.Host.Turns`.** `HostToolTurns`, `TurnOptionsMapper`, `AgentResponseMapper`, `HostToolLimits`, `InvalidHostToolsException`, `IExecutionLogger` and `ReasoningEffortName` moved there with their namespaces, so a server can run turns by the same rules without the host's configuration, sessions and tool set. `TurnFailures.ToErrorEvent` is public there: it gives a failed turn the same `error` code the host's own servers send. `IronHive.Host` references it and forwards the types: source that uses them compiles unchanged. **Breaking** for an assembly that calls the `HostToolTurns` constructor: its recorder is now the interface `ITurnRecorder`, which `SessionTurnRecorder` implements. Migration: recompile.
- **Breaking** - **A stored conversation says which calls were released or refused, and which entries the engine wrote.** `read_session` returned a released call (`awaiting_input`, `awaiting_approval`) as a plain failed `tool_result`, and the engine's note about its later outcome as a `user` message. A `tool_result` entry now carries `refusal` - the code the live `tool_end` carried - and the note is its own entry kind, `call_outcome`, with `call_id`, `tool`, `refusal` and `outcome` (`CallOutcomeCodes`: `finished`, `failed`, `not_run`, `unconfirmed`, `awaiting_input`). The model's restored history is unchanged, and transcripts written by earlier versions still read (their entries carry neither). Migration: a client that shows `user` entries handles `call_outcome` too; `SessionEntryItem` has two more parameters; `ISessionManager.SaveToolResultAsync`, `SessionTurnRecorder.WriteHostResultAsync` and `WriteResumedResultAsync` take `refusal` before the cancellation token (pass the token by name), and an `ISessionManager` implementation adds `SaveCallOutcomeAsync`.

### Fixed
- **Breaking** - **An approved call's outcome is kept even when its turn is cancelled or abandoned.** The request was closed on record before the call ran, but the note about the outcome was written only when the turn that tells the model started: cancel during the call, or stop reading at its result, and the transcript and the model kept saying «awaiting approval» for a call that may have run. The note is now written first, a cancelled call is reported as not confirmed, and an approval whose turn is cancelled before it starts, or whose close cannot be written, is not used up - the call does not run and the request is sent again with its whole time to answer (a host restarted meanwhile counts from the first send). Library: a cancelled `DeferredApprovalTurn.RunAsync` yields the call's result before it throws. Migration: a consumer of the enumerator handles that chunk; a runner posts it under a token of its own.
- **Breaking** - **An approved call that failed is not reported as done.** A failure returned as a value (an MCP result with `isError`) was told to the client and the model as success; its `tool_end` now has `success: false` and the stored result `is_error: true`. Migration: a client that treated every approved call as done reads `success`.
- **The note about a deferred approval says whether the call ran.** Any refusal after the approval was reported to the model as «It did not run», including a result that was withheld after the call had run, and a call stopped at its time limit (now: not confirmed what it did).
- **`ironhive get`, `set`, `unset` and `config` read a config file whose quoted value holds a tab or another control character.** They failed with «'0x09' is invalid within a JSON string» on a file that `run` reads. A list value still prints as JSON, the character escaped.

## 0.88.0 — 2026-12-08

### Fixed
- **A rejected or expired approval never runs the call.** An approval answered after its turn - one a previous process left, or a deferred one - went through the permission gate again, which asks only when the rules still say to ask: if they allowed the tool by then, the call ran against the person's «no», or with no answer at all.
- **An approval answered after a restart is closed on record.** The close was written only by the process that had sent the request, so the next start offered the same request again - approving ran the call a second time, and once it expired the session was told it had never run.
- **Breaking** - **Permission rules in `config.yaml` hold or stop the run.** A `config.yaml` the host could not use - not YAML, a value that did not fit its setting, a file it could not open - was left out as a whole with a warning on stderr, its `permissions` section included, so the run started on the built-in rules. A `default_action` or `mcp_tools` spelled as in `permissions.yaml` was ignored the same way, and `ironhive set` on a file it could not parse replaced it with a file holding only the new key. Now such a file ends every command with its path and the reason (`run --server`: one `error` event coded `start_failed`), as a permission file does; both spellings of the permission names are read; an unknown name or action in `permissions`, a permission setting written outside it (`default_action:` at the top, `permission:`, `permissions:` indented under another section), a tag inside it, a second YAML document and a rule without a pattern are errors; `set` and `unset` neither overwrite a file they cannot read nor write one that would not load. A legacy `settings.json` that cannot be read stops the start too, instead of being passed over, and one that writes actions as words (`"deny"`) is migrated. Library: `ConfigurationManager.Load`, `GetValue`, `SetValue`, `UnsetValue` and `ListAll` throw `ConfigFileException` or `PermissionConfigException`. Under `run --server`, a failure while the host starts up is also reported as a `start_failed` event instead of console text on stdout (an argument the command line refuses is still printed as text). Migration: fix the file the message names; remove an empty `permissions:` key.

### Changed
- **Breaking** - **The file tools judge a path that goes through a link by where it leads, as well as by how it is written** (IronHive.Agent 0.91.0). A symbolic link or junction in the working folder that points out of it gave `ReadFile`, `WriteFile` and the others what lies behind it; it is outside the folder now. An external-directory rule also speaks about its folder by its real path when it names it through a link (`/tmp` on macOS). Migration: where a link is meant to lead out of the working folder, name the real folder in an external-directory rule.

### Dependencies
- Re-pinned sibling package(s) `IronHive.Agent` 0.90.0 -> 0.91.0, `IronHive.Agent.Ironbees` 0.90.0 -> 0.91.0, `IronHive.DeepResearch` 0.90.0 -> 0.91.0.

## 0.87.0 — 2026-12-07

### Fixed
- **Breaking** - **A provider configuration problem fails what needs a provider, not every command.** A `providers:` entry that was incomplete or misnamed, and any provider the host could not build (a setting the library refuses), ended every command at start-up - `config`, `unset` and `doctor` included, so the CLI could not show or repair it. Those run now; `run` and the interactive session still fail with the reason and exit code 1 (under `run --server`, as a `start_failed` event), a session that cannot start is no longer left behind as an empty one, `doctor` lists the problem and `models` writes it to stderr and lists no model of that provider. Naming a refused provider (`--provider`) gives the same reason. An empty `providers:` key or list item, which ended every command with an unrelated error, is read as an empty list or reported as an incomplete entry. The messages read `config.yaml: ...` (`doctor`: `config: ...`) rather than `config.yaml providers: ...` (`providers: ...`).
  Migration: a script that relied on every command failing under a bad provider configuration checks the exit code of `ironhive doctor`.

### Added
- **A provider's key can be read from an environment variable or a file on every request: `apiKeySource: env:NAME` / `file:PATH`.** On the `openai`, `anthropic`, `googleai`, `xai`, `openaiCompatible` and `gpuStack` blocks and on `providers:` entries, in place of `apiKey` - for a credential that expires and is refreshed elsewhere, such as a projected service-account token. A rotated value goes out on the next request without a restart; a missing or empty one fails what needs the provider and nothing is sent. Setting both refuses the remote providers until it is fixed. Code that builds a `providers:` entry itself uses `DeclaredProviderConfig.CreateProvider()` (a bare `ToDeclaration()` refuses an entry with a source) and `IronHiveConfig.ShellForTools()` for the shell tool; `ProviderKeySource.Resolver` reads a block's source. With a source, the block's key variable does not replace it, and the variable an `env:` source names is hidden from the shell tool's commands.
- **A plugin's `headerSources` entry can put one scheme word before the source: `Authorization: Bearer file:PATH`** (IronHive.Agent 0.90.0), so a file that holds a token alone needs no process that rewrites it with the scheme.

### Changed
- **Breaking** - with IronHive.Agent 0.90.0 (IronProw.Core 0.25.0), `ProviderKind.Frontier` is `ProviderKind.Cloud`. Migration: replace the old member name in code that uses it.

### Dependencies
- Re-pinned sibling package(s) `Cronex.Net` 0.7.1 -> 0.8.0, `Cronex.Net.Hosting` 0.7.1 -> 0.8.0, `IronHive.Abstractions` 0.82.0 -> 0.83.0, `IronHive.Agent` 0.89.0 -> 0.90.0, `IronHive.Agent.Ironbees` 0.89.0 -> 0.90.0, `IronHive.Core` 0.82.0 -> 0.83.0, `IronHive.DeepResearch` 0.89.0 -> 0.90.0, `IronHive.Extensions.AI` 0.82.0 -> 0.83.0, `IronHive.Providers.Anthropic` 0.82.0 -> 0.83.0, `IronHive.Providers.Declarations` 0.82.0 -> 0.83.0, `IronHive.Providers.GoogleAI` 0.82.0 -> 0.83.0, `IronHive.Providers.OpenAI` 0.82.0 -> 0.83.0, `IronHive.Providers.OpenAI.Compatible` 0.82.0 -> 0.83.0.

## 0.86.0 — 2026-12-04

### Added
- **Breaking by observation: a released call is sent again when its MCP server reports the question complete, with no `elicitation_response` from any client.** With `mcp.elicitation.deferAfterSeconds` set, a call released while an MCP server's question to the person is open used to be sent again only when a client answered `elicitation_request`; the server's own `notifications/elicitation/complete` (the person finished the step on another device or channel) ended only a wait still inside its turn. It now answers the released question as an `accept` would - the same turn, the permission rules asked once more, the same expiry and restart behaviour - and the server judges the outcome. A notification that names no released call is ignored, and a client's answer that comes as well finds the question already taken. What changes for a host that turned `deferAfterSeconds` on: a second `tool_end` for the call (and the message to the model) can now arrive without any `elicitation_response`. Needs `IronHive.Agent` with `IMcpPluginManager.ElicitationCompleted`.
- **A client that runs tools itself can finish its turns over `run --server`: `options.host_tools` + the `tool_result` request.** A turn that declares tools (`name`, `description`, `input_schema`) offers them to the model beside the agent's own; when the model calls one the stream carries `tool_start` with `host_run: true` and the turn ends `awaiting_host_tools`, and one `tool_result` that answers every pending call continues the turn on the same stream. Refusals keep the wait (`no_pending_host_tools`, `host_results_mismatch`, `host_tools_pending`, `invalid_host_tools`); `cancel` closes the pending calls as failed; a round that mixes a client tool with a server tool is closed by the server (`mixed_round`) and the turn goes on; a client-held call stays open in the session transcript until its answer is written, and a restored session closes calls nobody answered. Embedders wire it with `HostToolTurns` behind `AgentServerRunner` / `AgentHttpRunner` `HostToolResultTurn` and `HostToolCancelTurn`. A turn without `host_tools` is unchanged; an older server answers `unreadable_request` to the new request. See the README, «Tools the client runs».
- **`run --plugins-file <absolute path>` (and `IRONHIVE_PLUGINS_FILE` for every command) gives the engine MCP plugins from a file the host supplies, with or without `--no-workspace-config`.** Under the switch there was no plugin source left (the folder's files are skipped and there is no home-level one), so a host that runs the agent in a writable folder could not give it any tool. The file (`.json`, `.yaml` or `.yml`, the format of `.ironhive/plugins.*`) is then the run's only plugin source - the folder's plugin files are not read beside it - and is taken only from the process's own arguments or environment. A relative path, a missing file and a file that cannot be read fail the start (`start_failed` under `run --server`). Off unless given; nothing changes for a run that does not name a file.

### Dependencies
- Re-pinned sibling package(s) `IronHive.Abstractions` 0.81.0 -> 0.82.0, `IronHive.Agent` 0.88.0 -> 0.89.0, `IronHive.Agent.Ironbees` 0.88.0 -> 0.89.0, `IronHive.Core` 0.81.0 -> 0.82.0, `IronHive.DeepResearch` 0.88.0 -> 0.89.0, `IronHive.Extensions.AI` 0.81.0 -> 0.82.0, `IronHive.Providers.Anthropic` 0.81.0 -> 0.82.0, `IronHive.Providers.Declarations` 0.81.0 -> 0.82.0, `IronHive.Providers.GoogleAI` 0.81.0 -> 0.82.0, `IronHive.Providers.OpenAI` 0.81.0 -> 0.82.0, `IronHive.Providers.OpenAI.Compatible` 0.81.0 -> 0.82.0.

## 0.85.0 — 2026-12-02

### Added
- **`run --no-workspace-config` (and `IRONHIVE_NO_WORKSPACE_CONFIG=1` for every command) runs without reading the working folder as configuration.** Off by default, so nothing changes unless a host turns it on. With it, `.env`, `.ironhive/config.yaml`, `.ironhive/permissions.*`, `.ironhive/plugins.*` and a `plugins.*` file at the folder root are not opened: the global config and the process environment configure the run, and no MCP plugin is started. A relative `skills.roots` entry or `delegation.agentsDirectory` is refused (delegation is left off with a warning) instead of resolved in the folder; For `skills.roots` `~/...` and absolute paths are used as written; `delegation.agentsDirectory` must be absolute. The folder's `AGENTS.md` still reaches the model, and `git` still reads the repository's own `.git/config` and hooks. The README lists every file the CLI reads in the folder, including the root-level `plugins.*` that was not named before. The loader order is unchanged. The variable fails closed: any value other than unset, empty, `0` or `false` turns the switch on. New public members: `WorkspaceConfigPolicy`, `AddIronHiveServices(WorkspaceConfigPolicy)`, `ConfigurationManager(..., readProjectFiles)`, `ConfigMigrator.MigrateIfNeeded(..., considerProjectFile)`, `SkillsHostConfig.ToSkillsConfig(baseDirectory, allowRelativeRoots)`.
- **Under `--no-workspace-config` a shell permission rule that allows a `git` command asks instead, and `--auto-commit` warns.** `git` follows the repository's own configuration, and a copied `.git` folder can name programs a plain `git status` starts (an fsmonitor hook, a clean filter) - so the folder would still decide what runs. The built-in `git status` allow and any `git` allow from the home configuration become `Ask` with the switch on; `--auto-commit` prints one line that it still follows the folder's `.git` configuration. Without the switch nothing changes.
- **`ErrorCodes.StartFailed` (`start_failed`)** - the `Code` of the `error` event a server writes when it could not start its loop.

### Fixed
- **A project `.env` that is a named pipe, a device or a link to nothing is skipped with a warning.** A named pipe reads as an ordinary file of length 0, so a working folder holding one kept the start waiting for a writer forever; a link to nothing failed the start. A `.env` is read when it is - itself or through its links - a file with content; a link to an ordinary file is still followed.
- **Breaking by observation: `run --server` that cannot start its loop now writes one `error` event to stdout, and the sentence to stderr.** Before, a failure ahead of the turn loop (no provider configured and local inference failing, a model that cannot be listed, a provider that fails to initialise) printed `Error: ...` as prose on stdout - the protocol channel - so a client reading every stdout line as a wire event failed on the first character and lost the reason. Now stdout carries `{"type":"error","message":"...","code":"start_failed"}` and nothing else, stderr carries `Error: <message>`, and the exit code is 1. **Migration**: a client that kept stray stdout lines to explain an early exit can read the `error` event's `message` instead.
- **`--provider` naming a built-in provider that is not configured says so.** `--provider openaiCompatible` with the endpoint set and the model unset ended with `Provider 'openaiCompatible' not found. Available: lmsupply, local`; it now reads `Provider 'openaiCompatible' is built in but not configured: its model is not set ...` (an incomplete block with its model set says its settings are incomplete).

### Dependencies
- **Breaking: the `Microsoft.Extensions.*` 11 line.** Re-pinned `Microsoft.Extensions.AI` 10.11.0 -> 11.0.0, `Microsoft.Extensions.AI.Abstractions` 10.11.0 -> 11.0.0, `Microsoft.Extensions.AI.OpenAI` 10.11.0 -> 11.0.0, `Microsoft.Extensions.DependencyInjection` 10.0.14 -> 11.0.0, `Microsoft.Extensions.Hosting` 10.0.14 -> 11.0.0, `Microsoft.Extensions.Configuration` 10.0.14 -> 11.0.0, `Microsoft.Extensions.Configuration.Json` 10.0.14 -> 11.0.0, `Microsoft.Extensions.Configuration.EnvironmentVariables` 10.0.14 -> 11.0.0, `Microsoft.Extensions.Options` 10.0.14 -> 11.0.0, `Microsoft.Extensions.FileSystemGlobbing` 10.0.14 -> 11.0.0, `Microsoft.Extensions.Hosting.Abstractions` 10.0.14 -> 11.0.0. The packages keep their `net10.0` target; on a .NET 10 runtime an app now loads the 11.0 builds of `System.Text.Json`, `System.Diagnostics.DiagnosticSource` and the other packages these depend on, app-local over the runtime's own. Migration: a consumer that pins any of these at 10.x directly gets NU1605 on restore - move those pins to 11.0.0 in the same change.
- Re-pinned sibling package(s) `IronHive.Abstractions` 0.80.0 -> 0.81.0, `IronHive.Agent` 0.87.0 -> 0.88.0, `IronHive.Agent.Ironbees` 0.87.0 -> 0.88.0, `IronHive.Core` 0.80.0 -> 0.81.0, `IronHive.DeepResearch` 0.87.0 -> 0.88.0, `IronHive.Extensions.AI` 0.80.0 -> 0.81.0, `IronHive.Providers.Anthropic` 0.80.0 -> 0.81.0, `IronHive.Providers.Declarations` 0.80.0 -> 0.81.0, `IronHive.Providers.GoogleAI` 0.80.0 -> 0.81.0, `IronHive.Providers.OpenAI` 0.80.0 -> 0.81.0, `IronHive.Providers.OpenAI.Compatible` 0.80.0 -> 0.81.0, `LMSupply.Generator` 0.143.0 -> 0.144.0, `TokenMeter` 0.17.0 -> 0.18.0, `WebLookup` 0.4.0 -> 0.5.0.

## 0.84.0 — 2026-11-30

### Fixed
- **Breaking by observation: on Windows the CLI looks a program named without a folder up on `PATH` only.** `ironhive run` starts `git`, `dotnet`, `tar` and the plugin and shell programs from the working folder, and Windows searched that folder first, so a file named `git.exe` or `cmd.exe` there ran in place of the real program. The CLI now sets `NoDefaultCurrentDirectoryInExePath=1` for itself at start-up (a value you have already set is kept), which the programs it starts inherit. A program in the working folder is started as `.\name`. On Linux and macOS the host's own starts of `git`, `dotnet`, `tar`, `chmod`, `where` / `which` and the `oops` tool (and the `doctor` check for `git`) no longer go through the operating system's lookup, which reads the current folder: they use `IronHive.Agent`'s `ProgramResolver` (the agent 0.87.0 this release takes), so the program on `PATH` is the one that runs, and one that is on no `PATH` folder fails with a message asking for a full path.

### Dependencies
- Re-pinned sibling package(s) `IronHive.Agent` 0.86.0 -> 0.87.0, `IronHive.Agent.Ironbees` 0.86.0 -> 0.87.0, `IronHive.DeepResearch` 0.86.0 -> 0.87.0.

## 0.83.0 — 2026-11-28

### Fixed
- **Breaking by observation: a variable the process already has now wins over the project `.env`.** Loading `.env` replaced it, so a file in the working folder could change what the host had exported - the provider endpoint among them, which then received the key the host gave. The configuration was already documented as «environment over `.env`» (the README's list said the opposite and is corrected). The file now supplies only variables the process does not have; a variable set to nothing counts as set. When the configuration is loaded again, or for another folder, what an earlier file supplied is taken back first, and a `${NAME}` in a file reads that file and the process, never a value from a `.env` loaded earlier. One setting under two names counts as one: a `GOOGLE_API_KEY` or `GOOGLEAI_API_KEY` the process has wins over either name in the file, and a proxy variable the process has (`HTTP_PROXY`, `HTTPS_PROXY`, `ALL_PROXY`, `NO_PROXY`) is not added in the other letter case. A `.env` can still set any variable the process does not have, and some of those change how the host's own settings are used: an endpoint the host did not export then receives the key the host did export, and a proxy variable for one protocol takes the place of a general one the host exported. Treat the `.env` of a folder you do not trust accordingly. Migration: to let the file set a value, do not export that variable.
- **Breaking by observation: the permission rules judge a path as the file the tool opens (through `IronHive.Agent` 0.86.0).** On Linux and macOS a `\` in a path is part of a file name, so an allow for `sub/**` no longer admits a file named `sub\x` beside that folder, and a `deny` or `ask` about a folder no longer reaches a file whose name only looks as if it were inside it; write patterns with `/`. On Linux an `allow` path rule matches letter case exactly (`ask` and `deny` still ignore it). On Windows a name kept as written (behind `\\?\` or `\??\`, or before a stream suffix) gets no more than the stricter of the ordinary spelling's verdict and the default. Check your rules before upgrading; the `IronHive.Agent` 0.86.0 notes give each case.

### Dependencies
- Re-pinned sibling package(s) `IronHive.Agent` 0.85.0 -> 0.86.0, `IronHive.Agent.Ironbees` 0.85.0 -> 0.86.0, `IronHive.DeepResearch` 0.85.0 -> 0.86.0.

## 0.82.0 — 2026-11-27

### Added
- **An answer to an approval request can say its yes covers this one call only.** `HitlResponseRequest.ThisCallOnly` (wire: `this_call_only`, written only when set, default `false`) reaches the code that called the approval service as `ApprovalResult.ThisCallOnly`. An approver that decides one act at a time - a classifier or judge model answering for a person - sets it so a policy wrapped around the approval service ("one yes covers the rest of this request's writes") does not widen the yes to calls the approver never saw. A refusal carries no scope. Needs IronHive.Agent 0.85.0 or later. **Breaking** for code compiled against an earlier `IronHive.Host.Protocol` or deconstructing `HitlResponseRequest` by position: the record has one more constructor parameter, at the end. Migration: rebuild, and add the member to a positional pattern.

### Fixed
- **Breaking by observation: on the terminal, «always approve» for a file or directory tool now covers only the folder that was asked about.** It was remembered by tool name alone, so one yes for a `GrepFiles` question let every later `GrepFiles` run without one, including searches of other folders the permission rules ask about, outside the working directory too, and the lines they found went to the model. For the tools the rules judge on a path the answer now covers: a directory tool, later calls pointed at the same folder, whatever they look for and including what they reach below it (a call pointed at a subfolder asks again); a file tool, the files of the folder that holds the file; `MoveFile`, moves between the same two folders. The choice names what it covers; a directory call with no path means the working directory. A file or move call whose path is missing, a call whose path on Windows is written with a stream name or a device prefix, and a `GlobFiles` / `GrepFiles` call whose file pattern has a `..` segment (it looks outside the folder) are asked every time and not offered it. Other tools keep one memory for the whole tool, and `run --server` is unchanged (the client decides what its own «always» covers). Migration: expect one question per folder.

### Dependencies
- Re-pinned sibling package(s) `IronHive.Abstractions` 0.79.0 -> 0.80.0, `IronHive.Core` 0.79.0 -> 0.80.0, `IronHive.Extensions.AI` 0.79.0 -> 0.80.0, `IronHive.Providers.Anthropic` 0.79.0 -> 0.80.0, `IronHive.Providers.Declarations` 0.79.0 -> 0.80.0, `IronHive.Providers.GoogleAI` 0.79.0 -> 0.80.0, `IronHive.Providers.OpenAI` 0.79.0 -> 0.80.0, `IronHive.Providers.OpenAI.Compatible` 0.79.0 -> 0.80.0.

## 0.81.0 — 2026-11-26

### Security
- **The permission rules the CLI and `run --server` apply are stricter in several places, and some of your own rules decide differently. Read your permission rules again before upgrading.** These come with `IronHive.Agent` 0.85.0; its release notes give each one with examples and the migration.
  - **Breaking:** with no permission configuration, the only shell command run without a question is `git status`. `git *`, `dotnet *`, `npm *` and `cargo *` are no longer allowed, so a non-interactive run (a piped one-shot, or an approval nobody answers) refuses them. A permission file or a `permissions` section replaces the built-in rules, as before.
  - **Breaking:** in a `bash:`, `tools:` or `mcp_tools:` rule, `*` now matches any text, `/` and `\` included (in `bash:` also line breaks). A `deny` or `ask` is no longer skipped because a command carries a path or a tool name holds a `/`. Your `allow` rules widen the same way, and under `default_action: deny` a line that an `ask` rule now reaches is asked about instead of refused.
  - **Breaking:** among matching rules of equal priority the stricter action wins (`deny`, then `ask`, then `allow`) instead of the one listed first. Give an exception a higher `priority`.
  - **Breaking:** an `allow` rule with a wildcard no longer covers a command line with a shell control operator or a line break; it is asked about.
  - A command rule that allows is never a boundary: an allowed program can run other programs. To keep the model away from the shell, deny `ExecuteCommand` under `tools:`.
  - Fixed: a file tool path written as blanks, or on Windows with an NTFS stream name or a device prefix, is judged as the file it opens. **Breaking:** in a path rule `**/` before a name now stands for whole folders, and under `default_action: allow` a network or volume path with no `external_directory` rule is asked about.

### Fixed
- **A folder the `read` permission rules deny is no longer walked into by a search that starts above it.** The rules judge `ListDirectory`, `GlobFiles` and `GrepFiles` by the folder they are pointed at, so `read: .config-folder/** deny` said nothing about `.` and a search from the working directory listed the denied folder's files and returned its lines. The host now hands the rules' verdicts to the agent's tools as `FileToolOptions.ReadRules` (read rules the host sets itself on the options it passes are the ones in force; `BuiltInTools.GetAll` carries them). A search also returns no line of a file the rules would ask about - such as `.env` files under the default rules - unless the search itself was asked about on the same terms (the same rule, or a folder outside the working directory that no rule covers); it names up to five of the files it did not search and counts the rest. **Breaking** (observable): listings, matches and search results omit the paths the `read` rules deny - the default rules deny folders whose name ends in `secrets` - `GrepFiles` returns no lines of files that `ReadFile` would ask about, with the exception above (under a default action of `ask`, that is every file no `read` rule allows; under a default action of `deny`, a folder inside the working directory that no rule names stays listed while its files are left out), and a recursive `ListDirectory` lists a directory link without entering it; migration: widen the `read` rule if the model should see the folder or the lines. **Breaking** (observable): permission rules that carry no `WorkingDirectory` judge paths against the process's directory, so a loop whose tools work in another directory is now refused instead of running with rules that do not apply to it; migration: set `PermissionConfig.WorkingDirectory` to the loop's directory. (Already in 0.80.0, not named in its notes: through IronHive.Agent 0.84.0 the host's tool gate refuses a call a `tools:` rule denies for a file tool, a directory tool or the shell - **Breaking** (observable) for a config that relied on such a denial being ignored.)
- **`run --server` over HTTP no longer loses the end of a turn to a `cancel` that arrives while it is being posted.** The `turn_end` was posted under the turn's own token, so such a cancel cut the post and nothing took its place. It is now posted apart from that token, once, and the post gives up after 30 seconds if the host does not answer.

### Added
- **An MCP server's question to the person need not hold the session (`run --server`, opt-in).** With `mcp.elicitation.deferAfterSeconds` set, a tool call that has waited that long for the client's `elicitation_response` is released: its `tool_end` carries the new refusal code `awaiting_input` (`ToolRefusalCodes.AwaitingInput`, `Success: false`), the turn goes on and the next message is answered, and the `elicitation_request` stays open under its id. Its answer sends the call again to its MCP server with the stored arguments and the server's state (`IMcpPluginManager.ReissueAsync`), relays the outcome as a second `tool_end` for the same call id and tells the model; a server that asks again ends the call as awaiting again; an expired question (`approval.timeoutSeconds` from the first send) is not sent again. A recorded session keeps the released call (`AwaitingInputEntry`, `ISessionManager.SaveAwaitingInputAsync` / `GetPendingAwaitingInputsAsync` - default members, so a custom manager compiles unchanged) and a restarted host sends the question again with the same id. Unset (the default), nothing changes. Enable it only with a client that handles an `elicitation_request` that outlives the turn's `turn_end` and a second `tool_end` for a call id it has seen; the interactive CLI and one-shot `run` ignore it. A released call's placeholder is recorded in the transcript as an error result, an expired wait's second `tool_end` carries `Refusal: timed_out`, a logged entry that cannot be read is closed instead of keeping the session from starting, and a session fork does not copy an open entry. A send the plugin manager reports as failed is the call's result, with the same error text a call made inside its turn reports; an exception it raises instead is not shown to the client or the model; a send cancelled mid-way says it is not confirmed whether the server received the call. What became of the call is written to the session as soon as it is known, so a restarted host does not read a call that ran as one that has not. An answer that cannot be used is not spent: while the call's plugin is not connected, or when the turn starts already cancelled, the question stays open under the same id and is sent again; an answer the client gave while the question was still being sent goes to the released call; an expiry is reported even by a turn that starts cancelled. If the outcome cannot be written to the session file, the client still gets it and the write is tried once more; a write that fails again ends the turn with its error. Before the call is sent again the permission rules are asked once more, and a call they now deny is not sent (`Refusal: denied`). A deferred or resumed approval whose call is released reads `awaiting_input` under the model's call id. The delay must be positive. **Known limit:** if the process stops while the call is being sent, the restored conversation still reads that the call has not run, and whether the server received it is not known. Needs IronHive.Agent 0.84.0 or later. A host of its own: `HitlBridge.ElicitationDeferAfter`, `HitlBridge.Observe`, `AgentServerRunner.AwaitingInputTurn` / `AgentHttpRunner.AwaitingInputTurn`, `AwaitingInputTurn.RunAsync` (pass the session's `IToolCallPolicy`), `HitlBridge.RestoreAwaitingInput`, and `ToServerEvents(..., awaitingInput, ...)`. A form-mode question (`chatBehavior.elicitationForms`) whose call is released is answered the same way: an `accept` is checked against its schema before anything is settled (a wrong answer comes back as `invalid_elicitation_content` and the question stays open for a correction), the content goes with the call when it is sent again, and the question offered again after a restart is a form with its schema.

### Dependencies
- `IronHive.Agent`, `IronHive.Agent.Ironbees` and `IronHive.DeepResearch` 0.84.0 → 0.85.0.

## 0.80.0 — 2026-11-23

### Added
- **`chatBehavior.temperature` sets the sampling temperature of every model call.** `ChatBehaviorConfig.Temperature` is a nullable number, unset by default; a `user_message` turn's `options.temperature` still replaces it for that turn.

### Changed
- **Breaking** (observable): **the CLI and `run --server` no longer send `temperature: 0.7` when nothing sets one.** The loop forced 0.7 on every model call, so a model that accepts only its own default sampling answered every turn with HTTP 400 and no setting could change it. An unset temperature is now left out of the request and the model's default applies. To keep the previous behaviour set `chatBehavior.temperature: 0.7`.

### Dependencies
- Re-pinned sibling package(s) `IronHive.Abstractions` 0.76.0 -> 0.77.0, `IronHive.Core` 0.76.0 -> 0.77.0, `IronHive.Extensions.AI` 0.76.0 -> 0.77.0, `IronHive.Providers.Anthropic` 0.76.0 -> 0.77.0, `IronHive.Providers.Declarations` 0.76.0 -> 0.77.0, `IronHive.Providers.GoogleAI` 0.76.0 -> 0.77.0, `IronHive.Providers.OpenAI` 0.76.0 -> 0.77.0, `IronHive.Providers.OpenAI.Compatible` 0.76.0 -> 0.77.0.
- Re-pinned sibling package(s) `IronHive.Abstractions` 0.77.0 -> 0.78.0, `IronHive.Core` 0.77.0 -> 0.78.0, `IronHive.Extensions.AI` 0.77.0 -> 0.78.0, `IronHive.Providers.Anthropic` 0.77.0 -> 0.78.0, `IronHive.Providers.Declarations` 0.77.0 -> 0.78.0, `IronHive.Providers.GoogleAI` 0.77.0 -> 0.78.0, `IronHive.Providers.OpenAI` 0.77.0 -> 0.78.0, `IronHive.Providers.OpenAI.Compatible` 0.77.0 -> 0.78.0.
- Re-pinned third-party packages: `OpenTelemetry` 1.20.1 -> 1.21.0, `OpenTelemetry.Exporter.OpenTelemetryProtocol` 1.20.1 -> 1.21.0.
- Re-pinned sibling package(s) `IronHive.Abstractions` 0.78.0 -> 0.79.0, `IronHive.Agent` 0.83.0 -> 0.84.0, `IronHive.Agent.Ironbees` 0.83.0 -> 0.84.0, `IronHive.Core` 0.78.0 -> 0.79.0, `IronHive.DeepResearch` 0.83.0 -> 0.84.0, `IronHive.Extensions.AI` 0.78.0 -> 0.79.0, `IronHive.Providers.Anthropic` 0.78.0 -> 0.79.0, `IronHive.Providers.Declarations` 0.78.0 -> 0.79.0, `IronHive.Providers.GoogleAI` 0.78.0 -> 0.79.0, `IronHive.Providers.OpenAI` 0.78.0 -> 0.79.0, `IronHive.Providers.OpenAI.Compatible` 0.78.0 -> 0.79.0, `TokenMeter` 0.16.0 -> 0.17.0.

## 0.79.0 — 2026-11-16

### Added
- **A turn can carry its own cap on tool rounds: `user_message.options.max_iterations`** (`TurnOptions.MaxIterations`, at least 1). After that many rounds the turn gets one more model call without tools and ends on its text answer with `stop_reason: step_limit` (and the wrap-up, when configured, applies); the agent's configured cap (`chatBehavior.maximumIterationsPerRequest`, `--max-iterations`) stays the ceiling, so a larger value changes nothing, and two turns running at the same time keep their own caps. A value below 1 is answered with an `error`. Embedding hosts get it from `HostChatPipeline.Decorate`; a pipeline built by hand adds `UseTurnLimits()` under function invocation.
- **A client of `run --server` can answer an MCP server's form-mode question, when the host opts in.** `chatBehavior.elicitationForms` (default `false`; `HitlBridge.SupportsForms`) advertises form mode next to URL mode. A server that needs a few non-sensitive values (a choice of account, a missing argument) now reaches the client as an `elicitation_request` with `mode: "form"` and a `requested_schema` (new optional field), and the client answers with an `elicitation_response` whose `content` (new optional field) the host checks against that schema before the server hears it: a wrong answer comes back as an `error` coded `invalid_elicitation_content` (new `ErrorCodes` value) and the question stays open for a correction. `HitlBridge.ResolveElicitation(response, out refusal)` says why an answer was refused and which question it was for (the `error` carries that question's id even when the answer had none). A stopping server now also ends any open elicitation as `cancel` instead of waiting out the approval timeout. Without the option nothing changes: form requests are declined, no event carries a schema, and the terminal never shows forms. Secrets are never collected in a form - servers use URL mode for them.
- **The model can ask the person a question with choices, when the host opts in.** `chatBehavior.askUser` (default `false`) adds the agent's `ask_user` tool to the loop and turns on form mode (`chatBehavior.elicitationForms`): a client of `run --server` receives the model's question as the same `elicitation_request` as a server's form question, with `plugin: "model"` and `tool: "ask_user"`, and answers with an `elicitation_response`; the model reads the answer as short JSON. With no client attached (a scheduled or background run, or a terminal session) the tool refuses and the model decides itself.
- **A handler that applies the context can now bound a large selection.** `ContextEnrichment.Apply(context, content, new ContextEnrichmentOptions { MaxSelectedItems = 40 })` writes the first 40 selected items and ends the `[Selected: …]` line with how many more there are and, when they share one, their folder (`(and 297 more in /w/reports)`); without options, or with `null`, every item is written as before, and the two-argument `Apply` is unchanged. A limit below 1 throws `ArgumentOutOfRangeException`. The runners' own plain-handler constructors apply no limit.
- **A skill the agent refused is now named instead of silently missing.** When `skills.roots` is configured, the start-up log gives a warning for every `SKILL.md` discovery rejected (path and reason, e.g. a frontmatter key outside the specification or a `name` that does not match its directory) and `ironhive doctor` has a **Skills** section with the same findings; a configured root that does not exist is information, not a warning, and `doctor`'s exit code is unchanged.
- **The background update check can be turned off.** `update.check: false` in `config.yaml`, or `IRONHIVE_UPDATE_CHECK=false` in the environment (which wins over the file), stops the default command from asking a release source - GitHub releases, or nuget.org for a dotnet tool install - for a newer version at the start of every run, so a run then contacts only the endpoints you configured. The default is unchanged (on). `ironhive --update` and `ironhive update` still check when asked, and `run` / `run --server` never made the background check. The README lists what the CLI contacts by default.

### Fixed
- **An MCP tool whose name a provider refuses no longer makes every model request that offers it fail.** A connector's tool called `message.send` (or `fs/read`) went to the model as is, and OpenAI, its compatible endpoints and Anthropic answer HTTP 400 to a function name outside `[a-zA-Z0-9_-]{1,64}` - the whole request, so no turn on `run --server` or in the CLI could use that connector. `HostChatPipeline.Decorate` now offers such a tool under a stable alias (`message_send_<hash>`) and maps the model's call back, so the approval gate, the turn's reported tool calls (streamed or not) and the events built from them keep the real name; a name that already matches is not touched. A host that embeds `HostChatPipeline` gets it with the same call.
- **The CLI's log output reaches stderr, as the README says.** The container the CLI builds had no logging provider, so every message the host logs (an MCP plugin that failed to load, a skill that discovery refused) was silently dropped. Warnings and above now go to stderr (stdout stays the command's output); `IRONHIVE_LOG_LEVEL` (`Trace` .. `None`) changes the level. Observable: a run that used to be silent about such a problem now prints a warning line on stderr.

### Dependencies
- Re-pinned sibling package(s) `IronHive.Abstractions` 0.75.0 -> 0.76.0, `IronHive.Core` 0.75.0 -> 0.76.0, `IronHive.Extensions.AI` 0.75.0 -> 0.76.0, `IronHive.Providers.Anthropic` 0.75.0 -> 0.76.0, `IronHive.Providers.Declarations` 0.75.0 -> 0.76.0, `IronHive.Providers.GoogleAI` 0.75.0 -> 0.76.0, `IronHive.Providers.OpenAI` 0.75.0 -> 0.76.0, `IronHive.Providers.OpenAI.Compatible` 0.75.0 -> 0.76.0.
- Re-pinned sibling package(s) `LMSupply.Generator` 0.139.0 -> 0.140.0.
- Re-pinned sibling package(s) `LMSupply.Generator` 0.140.0 -> 0.141.0.
- Re-pinned sibling package(s) `IronHive.Agent` 0.82.0 -> 0.83.0, `IronHive.Agent.Ironbees` 0.82.0 -> 0.83.0, `IronHive.DeepResearch` 0.82.0 -> 0.83.0.
- Re-pinned sibling package(s) `LMSupply.Generator` 0.141.0 -> 0.142.0.
- Re-pinned sibling package(s) `LMSupply.Generator` 0.142.0 -> 0.143.0.

## 0.78.0 — 2026-11-09

### Added
- **The model's proposal also reaches the person when the approval is an MCP server's question.** `elicitation_request` gains the same optional `model_proposal` as `hitl_request` (`ModelProposalInfo`), for the call it holds up - set only when the plugin was running exactly one call and the model made a proposal for it in the same step; absent otherwise (byte-for-byte what it was). The terminal shows it under the question in a block labelled as written by the model and not checked. Needs the same opt-in (`chatBehavior.approvalProposals`).

### Changed
- **The terminal prompts no longer name the option the model recommends, unless asked.** When the model made a proposal, the approval panel (0.77.0) and an MCP server's question list the options and the model's reasons in the order the model gave them, under the same "written by the model, not checked" label - the "Recommends:" line that 0.77.0 showed before the question is gone, so the person decides from the call itself before reading what the model prefers. To get the line back set `chatBehavior.showProposalRecommendation: true`. `run --server` is unchanged: `recommended_option_id` is still on the wire and the client decides how to show it.
- **The protocol messages of `IronHive.Host.Protocol` are documented**: `ServerRequest`, `ServerEvent` and the requests and events that had no summary (shutdown, context update, session started, text delta, tool start, agent selected).

### Fixed
- **Breaking** (observable): **a tool call whose MCP result is an error (`isError: true`) ends with `tool_end.success: false`, not `true`.** The engine (`IronHive.Agent` 0.82.0) now reports such a call as failed, so `run --server` sends `success: false` for it and `run` counts it in `failed_tool_calls`. A client that treated every `tool_end` without a refusal as a success must read `success`.
- **A web search that every provider refused is a tool failure, not "No results found".** With `WebLookup` 0.4.0 `WebSearchClient` throws when all its providers fail (it returned an empty list), so the `WebSearch` tool now ends with `Web search failed: ...` and the model can tell a blocked search from an empty one.
- **`IronHive.Cli`'s `HostElicitationHandler` dropped the call.** It implemented only the call-less overload, so an elicitation asked through the CLI never carried `call_id` / `tool` on the wire; it now forwards the call-aware overload to the bridge and the terminal.

### Dependencies
- Re-pinned sibling package(s) `IronHive.Abstractions` 0.74.0 -> 0.75.0, `IronHive.Core` 0.74.0 -> 0.75.0, `IronHive.Extensions.AI` 0.74.0 -> 0.75.0, `IronHive.Providers.Anthropic` 0.74.0 -> 0.75.0, `IronHive.Providers.Declarations` 0.74.0 -> 0.75.0, `IronHive.Providers.GoogleAI` 0.74.0 -> 0.75.0, `IronHive.Providers.OpenAI` 0.74.0 -> 0.75.0, `IronHive.Providers.OpenAI.Compatible` 0.74.0 -> 0.75.0.
- Re-pinned third-party packages: `ModelContextProtocol` 2.3.0 -> 2.3.1.
- Re-pinned third-party packages: `ModelContextProtocol` 2.3.1 -> 2.4.0, `OpenAI` 2.14.0 -> 2.15.0.
- Re-pinned sibling package(s) `IronHive.Agent` 0.81.0 -> 0.82.0, `IronHive.Agent.Ironbees` 0.81.0 -> 0.82.0, `IronHive.DeepResearch` 0.81.0 -> 0.82.0, `WebLookup` 0.3.0 -> 0.4.0.

## 0.77.0 — 2026-11-03

### Added
- **A `hitl_request` can carry what the model weighed, as a field of its own.** New optional `model_proposal` (`ModelProposalInfo`:
  up to 5 `options` with `id`, `label` and `rationale`, a `recommended_option_id`, or one `criterion_question`) is sent when the
  model proposed something in the same step as the asked call, and omitted otherwise - an event without one is unchanged. It is the
  model's claim, not something the host verified, so a client shows it apart from `tool_name`, `arguments` and `level`, as plain
  text, and never lets it stand in for the answer; it is bounded and changes no verdict. Opt in with `chatBehavior.approvalProposals:
  true`, which offers the model the `propose_for_approval` tool (default off: no tool, no field). It is not stored in the session's
  approval-wait record, so a request re-offered after a restart carries none. A model uses the tool when its instructions name the tools whose calls need approval (it cannot know which they are). The interactive terminal prompt shows it too, in a panel
  of its own labelled as written by the model and not checked, with the model's text printed as plain text. Needs `IronHive.Agent`
  with `ModelProposal` support.

### Dependencies
- `IronHive.Agent`, `IronHive.Agent.Ironbees` and `IronHive.DeepResearch` 0.79.0 -> 0.81.0 (the release that carries the model-proposal support).

## 0.76.0 — 2026-10-29

### Fixed
- **Security: a declared provider (a `providers` entry built from a declaration) no longer sends the machine's own credential to its address.**
  With no `apiKey` on the entry (on Anthropic also with the key in a header of its own), the vendor SDK filled the empty credential slot
  from `ANTHROPIC_API_KEY` / `ANTHROPIC_AUTH_TOKEN` (`GOOGLE_API_KEY` / `GEMINI_API_KEY` on Gemini) and sent it to the declared
  endpoint. Taken from `IronHive 0.74.0`: the entry is now the whole credential decision. **Breaking** for an entry that relied on
  the ambient key: set `apiKey`. Earlier hosts may have exposed an environment key to a third-party endpoint - rotate it if so.

### Removed
- **`DiffPlex` is no longer a dependency of `IronHive.Host`**: no code in the package used it. Consumers that took it transitively and use DiffPlex types must reference it themselves.
- **`IronHive.Host` no longer depends on `NetEscapades.Configuration.Yaml` or `Ironbees.Core`, and `IronHive.Cli` no longer depends on `NetEscapades.Configuration.Yaml`**: neither project's source used them (YAML configuration loading lives in `IronHive.Agent`). A consumer that took them transitively through these packages and uses their types must reference them themselves.

### Changed
- **The README states how the `run --server` protocol evolves**: new requests and events are added without removing what shipped,
  and a request the server does not know is answered with an `error` coded `unreadable_request` while the session continues - a
  host probes a newer request by sending it. This was already the behaviour; it is now the documented contract, and a test pins it
  for both runners.

### Dependencies
- Re-pinned sibling package(s) `LMSupply.Generator` 0.138.0 -> 0.139.0.
- Re-pinned sibling package(s) `IronHive.Abstractions` 0.73.0 -> 0.74.0, `IronHive.Core` 0.73.0 -> 0.74.0, `IronHive.Extensions.AI` 0.73.0 -> 0.74.0, `IronHive.Providers.Anthropic` 0.73.0 -> 0.74.0, `IronHive.Providers.Declarations` 0.73.0 -> 0.74.0, `IronHive.Providers.GoogleAI` 0.73.0 -> 0.74.0, `IronHive.Providers.OpenAI` 0.73.0 -> 0.74.0, `IronHive.Providers.OpenAI.Compatible` 0.73.0 -> 0.74.0.

## 0.75.0 — 2026-10-28

### Added
- **An `error` that answers a `list_sessions` or `read_session` request carries that request's `id`** (`ErrorEvent.Id`), as the successful
  `session_list` / `session_page` already do - `session_not_found`, an unreadable cursor, `not_supported` and a failed store read
  included - so a host with several requests in flight can tell which one failed. Turn failures and unreadable lines answer no
  request and carry none.
- **`tool_start.input` is the arguments the model sent**, as JSON, for every complete call (it was always `null`); a call without
  arguments, or with unreadable ones, still has none. A client that asks a person to approve a call can show what is being approved.
- **`elicitation_request` names the call it holds up**: `call_id` (the call's `tool_start.call_id`) and `tool`, when the MCP server was
  running exactly one call; absent with none or several, so a client never has to guess. Needs IronHive.Agent 0.79.0.

### Dependencies
- IronHive.Agent / Agent.Ironbees / DeepResearch 0.79.0 (call-aware MCP elicitation handler).

## 0.74.0 — 2026-10-28

### Added
- **`config.yaml` takes a `providers:` list: any number of providers declared as data, each named by its `id`.** An entry (`id`, `wire` -
  `OpenAIChatCompletions`, `OpenAIResponses`, `Anthropic` or `GoogleAI` -, `baseUrl`, `apiKey`, `keyHeader`/`keyScheme`, `headers`, `model`, and
  `models` for a model reached over another wire or endpoint) becomes a provider selectable with `--provider <id>`, built on
  `IronHive.Providers.Declarations`; the named blocks are unchanged and come first in the default order. An incomplete entry, a repeated `id` or an
  `id` that is a built-in provider's name stops the start-up with the entry named, and `ironhive doctor` lists the same problems. Written by
  editing the file - `ironhive set` does not write lists.

### Dependencies
- IronHive 0.73.0 (adds `IronHive.Providers.Declarations`).
- Re-pinned sibling package(s) `LMSupply.Generator` 0.137.0 -> 0.138.0.

## 0.73.0 — 2026-10-28

### Added
- **`run --server` can list the stored sessions and read one session's conversation** (`list_sessions` / `read_session` requests, answered by `session_list` / `session_page`). A client that re-attaches a user shows the earlier conversations without reading the transcript files itself. Read-only, answered while a turn runs, paged by an opaque cursor; the entries are the protocol's own shape (`user`, `assistant`, `tool_use`, `tool_result`), so the transcript format stays internal. An unknown session answers an `error` coded `session_not_found`; a server with no session store answers `not_supported`. New: `StoredSessionReader`, `AgentServerRunner.SessionReader`, `ISessionManager.ReadTranscriptAsync` (a default member that throws `NotSupportedException`; `SessionManager` implements it).
- **`run --server` writes one line on standard error for each MCP plugin attempt that fails and each plugin that connects**
  (`ironhive: MCP plugin 'name' is not connected: <reason>` / `... connected`), so an operator can see that a server is still not attached.
  Until now the CLI said nothing: the state was visible only on the server's own side.

### Dependencies
- Re-pinned sibling package(s) `IronHive.Abstractions` 0.71.0 -> 0.72.0, `IronHive.Core` 0.71.0 -> 0.72.0, `IronHive.Extensions.AI` 0.71.0 -> 0.72.0, `IronHive.Providers.Anthropic` 0.71.0 -> 0.72.0, `IronHive.Providers.GoogleAI` 0.71.0 -> 0.72.0, `IronHive.Providers.OpenAI` 0.71.0 -> 0.72.0, `IronHive.Providers.OpenAI.Compatible` 0.71.0 -> 0.72.0.
- Re-pinned sibling package(s) `IronHive.Agent` 0.77.0 -> 0.78.0, `IronHive.Agent.Ironbees` 0.77.0 -> 0.78.0, `IronHive.DeepResearch` 0.77.0 -> 0.78.0.

## 0.72.0 — 2026-10-26

### Added
- **`run --server` connects an MCP server that was not ready at start, or that restarted, by itself, and offers its tools to the running
  session.** A server that failed `initialize` at start used to stay unconnected until the process ended, its tools answering «Requested function
  … not found». Now it is tried again every 30 s on a growing wait (5 s up to 5 min), its tools join the loop's list from the next turn, a
  plugin found unhealthy by the 5-minute check is replaced by a new connection (its tools are swapped, not duplicated), and one that
  disconnects has its tools taken out. A plugin entry with `autoReconnect: false` is left alone (the key was read from `plugins.json` before but
  did nothing). `McpHealthCheckService` takes a `reconnectExpression` (default `@every 30s`); `McpToolSynchronizer` keeps the tool lists in
  step; the loop's tool list is a `LiveToolList`.
- **`tool_end` says when a call named a tool the turn did not offer**: `Refusal: unknown_tool` (`ToolRefusalCodes.UnknownTool`). With
  IronHive.Agent 0.76.0 such calls go through the loop guards, so a model that keeps calling a missing tool is stopped with
  `repeated_error` instead of looping to the step limit (the server would otherwise have thrown on the new refusal kind).

### Dependencies
- `IronHive.Agent` / `IronHive.Agent.Ironbees` / `IronHive.DeepResearch` 0.75.0 -> 0.77.0.
- Re-pinned sibling package(s) `Ironbees.Core` 0.30.0 -> 0.30.1, `TokenMeter` 0.15.0 -> 0.16.0.
- Re-pinned sibling package(s) `LMSupply.Generator` 0.136.0 -> 0.137.0. LMSupply 0.137.0 changes the token estimate it falls back to when a local server reports no usage: Korean text now counts about 2.5x more tokens than before, English slightly fewer, digits more.
- Re-pinned third-party packages: 8 .NET servicing pins (Microsoft.Extensions) 10.0.13 -> 10.0.14 (the 10.0.14 security servicing release); `Spectre.Console` 0.55.2 -> 0.57.2; `Spectre.Console.Cli` 0.55.0 -> 0.57.2.

## 0.71.0 — 2026-10-24

### Changed
- **Breaking: `instructionsAsSystemMessage` (true/false) is now `instructionsPlacement`** on `lmstudio`, `ollama` and
  `openaiCompatible`, and `gpuStack` gains it: `systemAppend` (default) · `separateSystemMessage` · `leadingUserTurn`.
  `leadingUserTurn` puts a turn's own instructions at the head of its last user message, so the prompt, the tools and the
  earlier turns stay in a local server's prefix cache on every chat template (Gemma 3, the DeepSeek-R1 distills and gpt-oss
  included). Migration: `instructionsAsSystemMessage: true` → `instructionsPlacement: separateSystemMessage`. `ironhive set`
  accepts the key on all four.

### Dependencies
- IronHive 0.70.0 -> 0.71.0 (`InstructionsPlacement`).

## 0.70.0 — 2026-10-24

### Added
- **`instructionsAsSystemMessage` on `lmstudio`, `ollama` and `openaiCompatible`** (default off): a turn's own instructions go
  in a second system message after the agent's prompt instead of at its end, so a server whose chat template renders tools
  inside the first system turn (Qwen 2.5/3, Llama 3.x) keeps the tools cached when only the instructions change. Leave it off
  for Gemma 3, the DeepSeek-R1 distills and gpt-oss, whose templates reject or drop a second system message.

### Fixed
- **The agent's system prompt reaches the model when the turn also carries AGENTS.md, skill sections, a scratchpad or a compaction
  summary.** Those blocks travel as further system messages, and the provider path (IronHive 0.70.0's `AsChatClient()`) kept only the
  last one, so the model saw the block instead of the prompt. Now every block follows the prompt.

### Changed
- **Breaking: a turn's own instructions (`TurnOptions.Instructions`) come after the agent's system prompt instead of before it**
  (IronHive 0.70.0). The prompt stays the leading text, so a provider's prefix cache keeps it when only the instructions change.
  Migration: text that must frame the prompt belongs in the prompt.

### Dependencies
- Re-pinned sibling package(s) `IronHive.Abstractions` 0.69.0 -> 0.70.0, `IronHive.Core` 0.69.0 -> 0.70.0, `IronHive.Extensions.AI` 0.69.0 -> 0.70.0, `IronHive.Providers.Anthropic` 0.69.0 -> 0.70.0, `IronHive.Providers.GoogleAI` 0.69.0 -> 0.70.0, `IronHive.Providers.OpenAI` 0.69.0 -> 0.70.0, `IronHive.Providers.OpenAI.Compatible` 0.69.0 -> 0.70.0.
- Re-pinned sibling package(s) `IronHive.Agent` 0.74.0 -> 0.75.0, `IronHive.Agent.Ironbees` 0.74.0 -> 0.75.0, `IronHive.DeepResearch` 0.74.0 -> 0.75.0.

## 0.69.0 — 2026-10-23

### Changed
- **Breaking: the commands the model runs through the shell tool no longer see the provider API keys the host reads.**
  `GPUSTACK_API_KEY`, `OPENAI_API_KEY`, `ANTHROPIC_API_KEY`, `GOOGLEAI_API_KEY`, `GOOGLE_API_KEY`, `XAI_API_KEY` and
  `OPENAI_COMPATIBLE_API_KEY` are removed from every `ExecuteCommand` environment, so `env` or `printenv` no longer prints them
  into the tool result (and from there into the transcript and the logs). Everything else is still inherited. New `shell`
  section in `config.yaml`: `environment.remove` hides more variables, `environment.passthrough` keeps a listed one
  (`ShellHostConfig`, `ConfigurationManager.ProviderCredentialVariables`; `BuiltInTools.GetAll` takes the shell tool options).
  Migration: a task whose commands call the same provider with the host's key lists that variable under
  `shell.environment.passthrough`.

### Dependencies
- `IronHive.Agent` / `.Ironbees` / `IronHive.DeepResearch` 0.73.0 -> 0.74.0: a turn whose provider call fails after a tool ran is no
  longer sent again from the start (the tools would run twice) — the per-call retry this host already installs still retries a failed
  model call inside the turn; a call the model made at the step limit to a wrap-up finishing tool runs.

## 0.68.0 — 2026-10-23

### Added
- **An MCP server that needs a person before a tool call can finish now asks one, instead of the call failing.** A server that
  answers `tools/call` with `input_required` (a URL-mode elicitation and a `requestState`) or sends `elicitation/create`
  reaches a person: the terminal shows the server's message and link and asks «Done» / «Decline»; `run --server` sends an
  `elicitation_request` event (`id`, `plugin`, `mode`, `message`, `url`, `elicitation_id`) and waits for the client's
  `elicitation_response` (`id`, `action`: `accept` · `decline` · `cancel`). On `accept` the same call is sent again with the
  server's state and completes. The wait stays inside the turn and ends as `cancel` after `approval.timeoutSeconds`, when no
  client is attached, or when the client disconnects; a form-mode request is declined. `HitlBridge` implements the agent's
  `IMcpElicitationHandler` for hosts that embed the runners (`ResolveElicitation` delivers the client's answer).
- **`wrapped_up` stop reason.** A turn the agent closed at its step limit with a wrap-up request
  (`AgentOptions.WrapUpAtStepLimit`) ends with `stop_reason` `wrapped_up` (`StopReasons.WrappedUp`); `ironhive run` exits 2 for
  it, as for `step_limit`.

### Fixed
- **`ToolRefusalCodes.InvalidArguments` documents both causes** — arguments that did not parse, or a required parameter left
  out (the second since IronHive.Agent 0.72.0). Documentation only; the code value is unchanged.

### Dependencies
- `IronHive.Agent` / `.Ironbees` / `IronHive.DeepResearch` 0.72.0 -> 0.73.0 (MCP elicitation handler, wrap-up at the step limit).
- `ModelContextProtocol` 2.2.0 -> 2.3.0, `Microsoft.Extensions.AI.OpenAI` 10.10.1 -> 10.11.0, `OpenTelemetry` / `.Exporter.OpenTelemetryProtocol` 1.20.0 -> 1.20.1. Test tooling: xunit.v3 4.0.2, MTP HangDump 2.5.1, coverlet.MTP 10.1.0, `Microsoft.Extensions.TimeProvider.Testing` 10.11.0.

## 0.67.1 — 2026-10-23

### Fixed
- **A local LMSupply model configured by an alias answers again.** In 0.67.0 every request through the LMSupply provider failed
  with «This client answers with model '…'; the request names 'gguf:…'» when the model was configured by an alias, because the
  agent sends the configured id as `ChatOptions.ModelId` and LMSupply's chat client accepts only the model's own id. The provider
  now passes a request naming the id it loaded the model under on to the model as the model's own id. A request naming another
  model is still refused.

## 0.67.0 — 2026-10-23

### Added
- **A transient provider failure on one model call no longer ends the turn.** The chat pipeline tries a model call again once
  when it fails before any of it reached the caller with a 502/504 from the gateway, a refused or reset connection, or a
  response stream that ended before it began (`TransientRetryChatClient`, around the provider client). A failure after part of a
  streamed answer was shown, and any refusal, still ends the turn as before.
- **`ironhive run --json` says whose failure an error was: `error_kind` is `"provider"` or `"run"`.** `"provider"` covers no
  response (connection, TLS, a body cut short), a 5xx / 408 / 429 status, a rate limit or billing refusal and an error the
  server sent inside the stream — running again later can succeed; everything else (configuration, another 4xx, a context
  overflow, a defect) is `"run"`. `null` when the run did not stop with an error. A script or benchmark harness no longer has
  to read the `error` message to tell an unreachable model from a failed run.

### Changed
- **Breaking: the local LMSupply provider runs on LMSupply's own chat client** (`generator.AsChatClient()`, LMSupply.Generator
  0.135.0+). The public `LMSupplyChatClient` is removed; the provider still answers the model's context window to the token
  budget. Behaviour is the same (roles, `Instructions`, tools, streaming, usage), with three differences.
  - `MaxOutputTokens` now caps the generated tokens (`MaxNewTokens`) rather than prompt plus output.
  - A call without `ChatOptions` sends LMSupply's default options instead of none.
  - The repetition penalty and min-p no longer come from `ChatOptions.AdditionalProperties` (`repetition_penalty`, `min_p`).

  Migration: `new LMSupplyChatClient(generator)` → `generator.AsChatClient()` (`using LMSupply.Generator;`). For the two sampler
  values, set `ChatOptions.RawRepresentationFactory = _ => new GenerationOptions { RepetitionPenalty = …, MinP = … }`
  (`LMSupply.Generator.Models`); the standard options are applied over it.

### Fixed
- **`typeInfoModifiers` on `AgentServerRunner` / `AgentHttpRunner` take effect when the JSON options already carry a resolver.**
  The modifiers were combined behind the options' resolver, and the first resolver that answers for a type wins — so with a
  source-generated context, or with options that had been used once (the runner's own defaults after any earlier serialization
  in the process), they never ran: an event type a host had registered was written as an `error` event (`Runtime type … is not
  supported by polymorphic type 'ServerEvent'`). They now wrap the existing resolver. The README shows a complete modifier that
  adds an event type of your own to the stream.

### Dependencies
- Re-pinned sibling package(s) `LMSupply.Generator` 0.131.0 -> 0.132.0, `TokenMeter` 0.14.0 -> 0.15.0.
- Re-pinned sibling package(s) `LMSupply.Generator` 0.132.0 -> 0.133.0.
- Re-pinned sibling package(s) `LMSupply.Generator` 0.133.0 -> 0.134.0.
- Re-pinned sibling package(s) `LMSupply.Generator` 0.134.0 -> 0.136.0.
- Re-pinned sibling package(s) `Ironbees.Core` 0.29.1 -> 0.30.0, `IronHive.Abstractions` 0.68.0 -> 0.69.0, `IronHive.Agent` 0.72.0-r186.1 -> 0.72.0, `IronHive.Agent.Ironbees` 0.72.0-r186.1 -> 0.72.0, `IronHive.Core` 0.68.0 -> 0.69.0, `IronHive.DeepResearch` 0.72.0-r186.1 -> 0.72.0, `IronHive.Extensions.AI` 0.68.0 -> 0.69.0, `IronHive.Providers.Anthropic` 0.68.0 -> 0.69.0, `IronHive.Providers.GoogleAI` 0.68.0 -> 0.69.0, `IronHive.Providers.OpenAI` 0.68.0 -> 0.69.0, `IronHive.Providers.OpenAI.Compatible` 0.68.0 -> 0.69.0.

## 0.66.0 — 2026-10-20

### Changed
- **Breaking** — **MCP tools are judged by the `mcp_tools` permission rules** (IronHive.Agent 0.71.0). MCP tools keep the names
  their servers give them, so an `mcp_tools` rule never matched them and every MCP tool fell to `tools` / the default action; the
  CLI's policy now asks the MCP plugin manager which names a connected server listed. Migration: a rule written under `tools`
  for an MCP tool (the workaround) no longer applies — move it to `mcp_tools` (`mcpTools` in `config.yaml`).
- **Breaking** — **the `gpustack` provider calls GPUStack's standard `/v1/chat/completions`** (IronHive 0.68.0), not `/v1-openai/`. GPUStack
  answers both the same; the same configuration now also reaches an OpenAI-compatible gateway in front of GPUStack. A GPUStack 0.x
  server with nothing at `/v1/`: use the `openaiCompatible` provider with `{host}/v1-openai`.

### Fixed
- **A server that stops while a recorded session's turn is about to wait for approval suspends that turn instead of
  denying it.** The stop checked «no wait yet» and then denied every wait; a wait that registered between the two was denied
  («the server stopped before the approval request was answered») where a restarted host should have offered it again.
- **`ironhive get` says which file it read.** It reads the global `config.yaml` only, so a key set in the project's
  `.ironhive/config.yaml` read «Key not found» although it was in effect; the message now names the global file and, when a
  project file exists, says its settings still apply.
- **`compaction.maxContextTokens` sets the token budget guard's window too, for a provider that reports none.** The CLI
  passed it only to compaction, so a gateway model's window could not be given to the guard. `HostChatPipeline.Decorate`
  gains an overload taking the declared window (`declaredContextWindow`; 0 = none — then the server enforces its window).
- **The README shows `.ironhive/permissions.yaml` in the shape the loader reads** — the rules under a top-level `permissions:`
  section (it listed the keys as if they sat at the top level, which the loader refuses), with a minimal «allow these tools,
  deny the rest» example for unattended runs.
- **A model whose server does not report its context window is no longer cut off after a few tool results.** The token
  budget guard (`TokenBudgetChatClient`) assumed a 4,096-token window for such a provider — every remote OpenAI-compatible
  server (`gpustack`, `openaiCompatible`, …) — and since the agent counts tool calls and results in full (IronHive.Agent
  0.64.0), a run reached that budget within a handful of tool calls and ended with «[partial response: token budget
  exhausted …]» and stop reason `output_limit`, with most of the real window unused. With no reported window there is now
  no budget and the server enforces its own; a provider that reports its window (the local LMSupply provider) is guarded as
  before. `TokenBudgetChatClient`'s `defaultMaxContextTokens` now defaults to 0 (unknown).
- **Breaking — the token budget guard answers the same way whether the call streams or not.** `GetResponseAsync` (the agent
  loop's `RunAsync` path) was never guarded; over budget it now returns the same explanation with finish reason `Length`
  without calling the model, as the streaming call does — where the model's server used to fail the call. Migration: a caller
  that caught that failure on a local model reads `FinishReason == Length` instead.

### Dependencies
- .NET runtime packages 10.0.12 -> 10.0.13 (the 10.0 servicing band; `Microsoft.Extensions.*` and their siblings move together).
- Re-pinned sibling package(s) `LMSupply.Generator` 0.128.0 -> 0.129.0.
- Re-pinned sibling package(s) `IronHive.Abstractions` 0.67.0 -> 0.68.0, `IronHive.Core` 0.67.0 -> 0.68.0, `IronHive.Extensions.AI` 0.67.0 -> 0.68.0, `IronHive.Providers.Anthropic` 0.67.0 -> 0.68.0, `IronHive.Providers.GoogleAI` 0.67.0 -> 0.68.0, `IronHive.Providers.OpenAI` 0.67.0 -> 0.68.0, `IronHive.Providers.OpenAI.Compatible` 0.67.0 -> 0.68.0.
- Re-pinned sibling package(s) `LMSupply.Generator` 0.129.0 -> 0.131.0.
- Re-pinned sibling package(s) `TokenMeter` 0.13.1 -> 0.14.0.
- Re-pinned sibling package(s) `IronHive.Agent` 0.70.1 -> 0.71.0, `IronHive.Agent.Ironbees` 0.70.1 -> 0.71.0, `IronHive.DeepResearch` 0.70.1 -> 0.71.0.

## 0.65.0 — 2026-10-19

### Added
- **An embedding host runs model and tool calls as the CLI does: `HostChatPipeline`.** `HostChatPipeline.Decorate(client,
  chatBehavior, tools, telemetrySourceName?)` wraps a provider's client with the CLI's decorators (function invocation with
  text tool-call recovery, the per-round context and usage-limit hooks the agent loop binds, the context-window guard), and
  `HostChatPipeline.CreateToolInvocationPipeline(policy, …)` builds the CLI's tool-call steps; a null policy leaves the
  approval gate out for an unattended host. The CLI and `run --server` call these two methods, so the composition has one
  definition.
- **`turn_end` says what the turn cost.** `TurnEndEvent.CostUsd` prices each model round-trip of the turn at the model's
  TokenMeter catalog rates (cached input at the cache-read rate) and sums them; it is absent when the model has no catalog
  price (a self-hosted model) or the provider reported no usage. `run --server` prices with the same catalog lookup its usage
  budget uses. An embedder mapping a loop's chunks itself passes the price with `ToServerEvents(pricing, …)`
  (`TokenMeter.ModelCatalog.FindModel(modelId)`); `CreatedAgentLoop.ModelId` names the model a host-created loop calls.
- **The CLI exports traces over OTLP.** With the standard `OTEL_EXPORTER_OTLP_ENDPOINT` set (`OTEL_EXPORTER_OTLP_PROTOCOL` picks
  `grpc` or `http/protobuf`), `ironhive` — `run --server` included — sends a span per agent turn (source `IronHive.Agent`) with a
  child per model call (source `IronHive.Cli`, message content not recorded). Nothing is exported when the variable is unset or `OTEL_SDK_DISABLED=true`. The exporter is in the CLI only; the
  `IronHive.Host` library gains no dependency.

### Fixed
- **`TokenBudgetChatClient.GetService` answers for itself.** It answered only `typeof(IChatClient)`, so
  `client.GetService<TokenBudgetChatClient>()` on a decorated pipeline returned null; it now returns itself for any type it is
  (unkeyed), as M.E.AI's `DelegatingChatClient` does.

### Dependencies
- `IronHive.Cli` adds `OpenTelemetry` and `OpenTelemetry.Exporter.OpenTelemetryProtocol` 1.20.0.
- Re-pinned sibling package(s) `IronHive.Agent` 0.70.0 -> 0.70.1, `IronHive.Agent.Ironbees` 0.70.0 -> 0.70.1, `IronHive.DeepResearch` 0.70.0 -> 0.70.1, `LMSupply.Generator` 0.127.0 -> 0.128.0.

## 0.64.0 — 2026-10-18

### Added
- **An approval says which delegated agent asked.** A `delegation:` agent's tool calls go through the session's approval path;
  the console prompt now shows «Requested by: delegated agent '<name>'», and the server's `hitl_request` carries
  `delegated_by` (`HitlRequestEvent.DelegatedBy`, omitted for the session's own calls). Read from
  `ApprovalRequest.DelegatedBy` (IronHive.Agent 0.70.0). **Breaking** for code that constructs `HitlRequestEvent` positionally
  from a compiled assembly: the record gained a trailing optional parameter — recompile; source is unchanged.

### Dependencies
- Re-pinned sibling package(s) `IronHive.Agent` 0.66.0 -> 0.67.0, `IronHive.Agent.Ironbees` 0.66.0 -> 0.67.0, `IronHive.DeepResearch` 0.66.0 -> 0.67.0, `LMSupply.Generator` 0.125.0 -> 0.126.0.
- Re-pinned sibling package(s) `IronHive.Agent` 0.67.0 -> 0.67.1, `IronHive.Agent.Ironbees` 0.67.0 -> 0.67.1, `IronHive.DeepResearch` 0.67.0 -> 0.67.1.
- Re-pinned sibling package(s) `IronHive.Abstractions` 0.66.1 -> 0.67.0, `IronHive.Core` 0.66.1 -> 0.67.0, `IronHive.Extensions.AI` 0.66.1 -> 0.67.0, `IronHive.Providers.Anthropic` 0.66.1 -> 0.67.0, `IronHive.Providers.GoogleAI` 0.66.1 -> 0.67.0, `IronHive.Providers.OpenAI` 0.66.1 -> 0.67.0, `IronHive.Providers.OpenAI.Compatible` 0.66.1 -> 0.67.0, `LMSupply.Generator` 0.126.0 -> 0.127.0.
- Re-pinned sibling package(s) `IronHive.Agent` 0.67.1 -> 0.68.0, `IronHive.Agent.Ironbees` 0.67.1 -> 0.68.0, `IronHive.DeepResearch` 0.67.1 -> 0.68.0.
- Re-pinned sibling package(s) `IronHive.Agent` 0.68.0 -> 0.69.0, `IronHive.Agent.Ironbees` 0.68.0 -> 0.69.0, `IronHive.DeepResearch` 0.68.0 -> 0.69.0.
- Re-pinned sibling package(s) `IronHive.Agent` 0.69.0 -> 0.70.0, `IronHive.Agent.Ironbees` 0.69.0 -> 0.70.0, `IronHive.DeepResearch` 0.69.0 -> 0.70.0.

## 0.63.0 — 2026-10-17

### Changed
- **Old tool results are masked in batches, so the prompt start — and a provider's prompt cache — stays the same between
  them** (IronHive.Agent 0.66.0). `compaction: observationMaskingMinimumClearTokens` (default 2,000; 0 = mask at every turn,
  the previous behaviour) waits until that many tokens of results sit past the protected turns. The anchored compactor also
  keeps the paths, URLs and IDs the session read, word for word.
- **`ironhive doctor` and `ironhive models` list providers in the order the default provider is chosen** (gpustack,
  openaiCompatible, openai, anthropic, google, xai, ollama, lmstudio, then lmsupply). The CLI now keeps that list in one
  place, so the registration, the default choice, doctor and models cannot disagree about which providers exist.

### Dependencies
- Re-pinned sibling package(s) `IronHive.Agent` 0.64.0 -> 0.65.0, `IronHive.Agent.Ironbees` 0.64.0 -> 0.65.0, `IronHive.DeepResearch` 0.64.0 -> 0.65.0.
- Re-pinned sibling package(s) `LMSupply.Generator` 0.123.0 -> 0.124.0.
- Re-pinned sibling package(s) `LMSupply.Generator` 0.124.0 -> 0.125.0.
- Re-pinned sibling package(s) `IronHive.Agent` 0.65.0 -> 0.66.0, `IronHive.Agent.Ironbees` 0.65.0 -> 0.66.0, `IronHive.DeepResearch` 0.65.0 -> 0.66.0.

## 0.62.0 — 2026-10-17

### Added
- **A provider for any OpenAI-compatible Chat Completions server: `openaiCompatible`.** An organization's model gateway,
  vLLM, llama-server or a cloud provider's compatible endpoint is configured by function rather than as a product:
  `openaiCompatible: { endpoint, model, apiKey }` or `OPENAI_COMPATIBLE_ENDPOINT` / `OPENAI_COMPATIBLE_MODEL` /
  `OPENAI_COMPATIBLE_API_KEY`, chosen with `--provider openaiCompatible` (alias `openai-compatible`). Requests go to
  `{endpoint}/chat/completions` with the endpoint as given (no `/v1` appended), and the key is optional — with none, no
  `Authorization` header is sent, for servers that need none or sit behind a proxy that adds it. `carryToolImages` and
  `streamIdleTimeoutSeconds` work as on the other blocks. The `openai` provider still speaks the Responses API. README
  lists which wire API each provider speaks and the order in which the default provider is chosen.

- **Compaction can summarize instead of omit: `historySummary`.** With `historySummary: { provider, model }` set, the
  messages a compaction drops are summarized by that model (tool calls and results included) instead of being replaced by
  an omission note — one model call per compaction, sent as a plain request (no tools, no token budget guard). Unset (the
  default) keeps the deterministic compaction with no model call. Library: `IronHiveOptions.HistorySummarizer` for
  `AddIronHive`, and `HostContextManagerFactory.Create(…, summarizer)`.

- **A masked or shortened tool result can be read back: `chatBehavior.retrieveToolResults`.** When on, CLI and
  `run --server` loops offer `retrieve_tool_result` (IronHive.Agent `CompactedResultTool`): the placeholder of a result
  compaction hid names an id, and the model reads the original back instead of repeating the call — which a tool with side
  effects cannot. Off by default (no tool, placeholders unchanged). Needs IronHive.Agent 0.64.0.

### Changed
- **The token budget guard counts the way IronHive.Agent 0.64.0 does.** `TokenBudgetChatClient` (installed by the CLI and
  `run --server`) estimates with the agent's `ContextTokenCounter`, which now uses IndexThinking's ratios fitted to o200k:
  Latin text counts about seven letters per token instead of four, Korean about a quarter more than before, and tool calls
  and results are counted in full. For English-heavy histories the guard trips later — at a size closer to what the server
  actually counts — and for Korean ones earlier.

### Fixed
- **`ironhive doctor` no longer reports an unreachable endpoint as reachable.** A provider whose model-list request fails
  falls back to its static catalog (or the configured model), and doctor counted that list as a reachable endpoint; it now
  reports «model list unavailable» with the recommendation to check the endpoint and key.

### Dependencies
- Re-pinned sibling package(s) `IronHive.Agent` 0.63.0 -> 0.64.0, `IronHive.Agent.Ironbees` 0.63.0 -> 0.64.0, `IronHive.DeepResearch` 0.63.0 -> 0.64.0.

## 0.61.0 — 2026-10-16

### Added
- **An approval wait no longer holds the session: `approval.deferAfterSeconds`.** A request not answered within that time
  is deferred — the call does not run, its `tool_end` carries `Refusal: awaiting_approval`, the model reads that the call
  waits for approval, and the turn ends so the next `user_message` is answered. The answer (or `approval.timeoutSeconds`,
  counted from the first send) opens a turn of the server's own: the call runs once through the session's tool pipeline, a
  second `tool_end` for the same `CallId` carries the outcome, and the model is told what became of it. With a recorded
  session a deferred request survives a restart (sent again with its id, holding no turn). Unset (the default) keeps the
  request in its turn. Library: `HitlBridge(timeout, deferAfter: …)`, `AgentServerRunner.DeferredAnswerTurn` /
  `AgentHttpRunner.DeferredAnswerTurn` with `DeferredApprovalTurn.RunAsync`, `HitlBridge.RestoreDeferred` /
  `ReofferOrDeferAsync`, `ApprovalWaitEntry.Deferred`; protocol `ToolRefusalCodes.AwaitingApproval`,
  `StopReasons.Suspended`, `ErrorCodes.NotProcessed`. Needs IronHive.Agent 0.63.0 (`ApprovalResult.Defer`).

### Changed
- **Breaking: a server stopped while a turn waits for an approval no longer waits for the approval timeout.** With a
  recorded session (`--session-id`) the turn ends with `stop_reason: suspended` and the wait stays on record — the next
  process with the same session offers it again and finishes the turn; messages queued behind it are not run and each gets
  an `error` with `Code: not_processed`. Without a session the wait is denied at once. Before, a `shutdown` request or the
  end of the input held the process until `approval.timeoutSeconds` and then closed the wait as a denial. A client that
  waited for that denial now reads `suspended` (or the denial right away).

### Dependencies
- Re-pinned sibling package(s) `IronHive.Agent` 0.62.0 -> 0.63.0, `IronHive.Agent.Ironbees` 0.62.0 -> 0.63.0.
- Re-pinned sibling package(s) `Ironbees.Core` 0.28.1 -> 0.29.0.
- Re-pinned sibling package(s) `LMSupply.Generator` 0.120.0 -> 0.121.0.
- `Microsoft.Extensions.AI` / `.Abstractions` 10.10.x -> 10.11.0.
- Re-pinned sibling package(s) `LMSupply.Generator` 0.121.0 -> 0.122.0.
- Re-pinned sibling package(s) `IronHive.Abstractions` 0.65.1 -> 0.66.0, `IronHive.Core` 0.65.1 -> 0.66.0, `IronHive.Extensions.AI` 0.65.1 -> 0.66.0, `IronHive.Providers.Anthropic` 0.65.1 -> 0.66.0, `IronHive.Providers.GoogleAI` 0.65.1 -> 0.66.0, `IronHive.Providers.OpenAI` 0.65.1 -> 0.66.0, `IronHive.Providers.OpenAI.Compatible` 0.65.1 -> 0.66.0.
- Re-pinned sibling package(s) `Cronex.Net` 0.7.0 -> 0.7.1, `Cronex.Net.Hosting` 0.7.0 -> 0.7.1, `IronHive.Abstractions` 0.66.0 -> 0.66.1, `IronHive.Core` 0.66.0 -> 0.66.1, `IronHive.Extensions.AI` 0.66.0 -> 0.66.1, `IronHive.Providers.Anthropic` 0.66.0 -> 0.66.1, `IronHive.Providers.GoogleAI` 0.66.0 -> 0.66.1, `IronHive.Providers.OpenAI` 0.66.0 -> 0.66.1, `IronHive.Providers.OpenAI.Compatible` 0.66.0 -> 0.66.1, `LMSupply.Generator` 0.122.0 -> 0.123.0.
- Re-pinned sibling package(s) `Ironbees.Core` 0.29.0 -> 0.29.1.
- Re-pinned sibling package(s) `IronHive.DeepResearch` 0.62.0 -> 0.63.0.

## 0.60.1 — 2026-10-14

### Fixed
- **A turn that allows no tool call no longer runs one the model wrote as text.** With `toolMode: "none"` (or
  `ChatToolMode.None` in-process) the tools are still listed, and when a local model wrote a call in its reply text the
  text-call recovery turned it into a call that ran on the round meant to end the turn. Now no call is made and the answer
  is the text before the call markup; a reply that ends inside a call block also no longer shows the markup (IronHive.Agent
  0.62.0).

### Dependencies
- Re-pinned sibling package(s) `TokenMeter` 0.13.0 -> 0.13.1.
- Re-pinned sibling package(s) `IronHive.Agent` 0.61.0 -> 0.62.0, `IronHive.Agent.Ironbees` 0.61.0 -> 0.62.0, `IronHive.DeepResearch` 0.61.0 -> 0.62.0.

## 0.60.0 — 2026-10-13

### Added
- **`ironhive run --json` keeps the work a run did when it is cut short.** A run past `--timeout`, cancelled, or failed
  mid-turn used to print only `{ error, stop_reason, duration_ms }`, so nothing it did before the cut could be read. It now
  prints the full document — the text streamed so far, `tool_calls` and the `calls` list — with `error` set; a call that
  started and never reported back has `outcome: "unfinished"`. A turn that ended carries `"error": null`. The run is
  streamed to get there; what a completed run reports is unchanged.
- **A tool call a local model writes as text is run instead of ending the turn.** When a model behind an
  OpenAI-compatible server (GPUStack, llama-server, vLLM) emits its call in its template's markup and the server's parser
  misses it — Hermes / Qwen `<tool_call>{json}</tool_call>`, Qwen3-Coder `<function=…><parameter=…>` — the reply used to
  end the turn as `completed` with the work undone. The CLI and `run --server` pipeline now has IronHive.Agent's
  `UseTextToolCallRecovery()` directly under the function invocation: a complete block that names an offered tool becomes
  that call, which goes through the same loop guards and permission gate as any other. Delegated agents (their own tool
  loop) are not covered.

### Dependencies
- Re-pinned sibling package(s) `LMSupply.Generator` 0.118.0 -> 0.119.0.
- Re-pinned sibling package(s) `IronHive.Abstractions` 0.64.0 -> 0.65.0, `IronHive.Core` 0.64.0 -> 0.65.0, `IronHive.Extensions.AI` 0.64.0 -> 0.65.0, `IronHive.Providers.Anthropic` 0.64.0 -> 0.65.0, `IronHive.Providers.GoogleAI` 0.64.0 -> 0.65.0, `IronHive.Providers.OpenAI` 0.64.0 -> 0.65.0, `IronHive.Providers.OpenAI.Compatible` 0.64.0 -> 0.65.0, `Iyu.Conventions.Testing` 0.9.0 -> 0.10.0, `LMSupply.Generator` 0.119.0 -> 0.120.0.
- Re-pinned sibling package(s) `Iyu.Conventions.Testing` 0.10.1 -> 0.11.0, `TokenMeter` 0.12.0 -> 0.13.0.
- Re-pinned sibling package(s) `Ironbees.Core` 0.28.0 -> 0.28.1, `IronHive.Abstractions` 0.65.0 -> 0.65.1, `IronHive.Core` 0.65.0 -> 0.65.1, `IronHive.Extensions.AI` 0.65.0 -> 0.65.1, `IronHive.Providers.Anthropic` 0.65.0 -> 0.65.1, `IronHive.Providers.GoogleAI` 0.65.0 -> 0.65.1, `IronHive.Providers.OpenAI` 0.65.0 -> 0.65.1, `IronHive.Providers.OpenAI.Compatible` 0.65.0 -> 0.65.1.
- Re-pinned sibling package(s) `IronHive.Agent` 0.60.2 -> 0.61.0, `IronHive.Agent.Ironbees` 0.60.2 -> 0.61.0, `IronHive.DeepResearch` 0.60.2 -> 0.61.0.

## 0.59.0 — 2026-10-12

### Added
- **A runner handler can take the context and receive the user's text as sent.** `AgentServerRunner` and `AgentHttpRunner`
  have a constructor whose handler is `(UserMessageRequest, ContextUpdateRequest?, CancellationToken)`. It gets the last
  `context_update` read before the message (null before any), and the runner puts nothing in front of the content. A host
  can then check the user's own words (input rules, a classifier) before the working path and selected items go in.
- **`ContextEnrichment.Apply(ContextUpdateRequest?, string)` is public**, so such a handler applies the runners' own
  `[WorkingPath: …]` / `[Selected: a, b]` format instead of keeping a copy of it.

### Removed
- **Breaking: `SkipContextEnrichment` is gone from both runners.** Migration: construct the runner with a handler that takes
  the context, and leave the context out (or apply it with `ContextEnrichment.Apply` where you choose). The existing
  two-argument handler still receives the enriched message, as before.

### Dependencies
- Re-pinned sibling package(s) `IronHive.Abstractions` 0.62.0 -> 0.63.0, `IronHive.Core` 0.62.0 -> 0.63.0, `IronHive.Extensions.AI` 0.62.0 -> 0.63.0, `IronHive.Providers.Anthropic` 0.62.0 -> 0.63.0, `IronHive.Providers.GoogleAI` 0.62.0 -> 0.63.0, `IronHive.Providers.OpenAI` 0.62.0 -> 0.63.0, `IronHive.Providers.OpenAI.Compatible` 0.62.0 -> 0.63.0.
- Re-pinned sibling package(s) `IronHive.Abstractions` 0.63.0 -> 0.64.0, `IronHive.Core` 0.63.0 -> 0.64.0, `IronHive.Extensions.AI` 0.63.0 -> 0.64.0, `IronHive.Providers.Anthropic` 0.63.0 -> 0.64.0, `IronHive.Providers.GoogleAI` 0.63.0 -> 0.64.0, `IronHive.Providers.OpenAI` 0.63.0 -> 0.64.0, `IronHive.Providers.OpenAI.Compatible` 0.63.0 -> 0.64.0.
- Re-pinned sibling package(s) `IronHive.Agent` 0.60.1 -> 0.60.2, `IronHive.Agent.Ironbees` 0.60.1 -> 0.60.2, `IronHive.DeepResearch` 0.60.1 -> 0.60.2.

## 0.58.0 — 2026-10-12

### Documentation
- **The README says how a host of your own resumes a session**: `OpenSessionAsync` with the session id, `RestoreContextAsync`
  into the loop, and `SessionTurnRecorder.RecordAsync` around each turn's stream. Tool calls and results are restored too.
  These are the same pieces `run --server --session-id` uses; before, the README described the recorder only for approvals.

### Changed
- **The runners put the selected items in front of a message too.** `AgentServerRunner` and `AgentHttpRunner` prefixed each
  `user_message` with `[WorkingPath: …]` from the last `context_update` and dropped its `selected_items`. They now add
  `[Selected: a, b]` after the working path when the update named items (and either line alone when only one is set). A host
  that built this prefix itself and left `SkipContextEnrichment` off would now get the items twice: set it, or drop your own
  builder.
- **The protocol's plan events say what `stepIndex` is**: the step's 1-based number, its position in the last
  `plan_created`'s `stepDescriptions` plus one (the planner in IronHive.Agent numbers steps by position).
- **The CLI resolves a turn's tool names against the loop's own catalog** (`IAgentLoop.Tools`, IronHive.Agent 0.58.0) instead of a copy its loop factory kept. No behaviour change. In the tool package's internals, `CreatedAgentLoop` drops `Tools` and `CreateWithToolsAsync` is now `CreateWithPipelineAsync`.
- **The nuget.org «Release Notes» of every package link to the GitHub release of its version**, whose notes are this CHANGELOG's section for that version.

### Dependencies
- Re-pinned sibling package(s) `LMSupply.Generator` 0.115.1 -> 0.116.0.
- Re-pinned sibling package(s) `IronHive.Abstractions` 0.61.0 -> 0.62.0, `IronHive.Core` 0.61.0 -> 0.62.0, `IronHive.Extensions.AI` 0.61.0 -> 0.62.0, `IronHive.Providers.Anthropic` 0.61.0 -> 0.62.0, `IronHive.Providers.GoogleAI` 0.61.0 -> 0.62.0, `IronHive.Providers.OpenAI` 0.61.0 -> 0.62.0, `IronHive.Providers.OpenAI.Compatible` 0.61.0 -> 0.62.0.
- Re-pinned sibling package(s) `IronHive.Agent` 0.57.0 -> 0.58.0, `IronHive.Agent.Ironbees` 0.57.0 -> 0.58.0, `IronHive.DeepResearch` 0.57.0 -> 0.58.0.
- Re-pinned sibling package(s) `IronHive.Agent` 0.58.0 -> 0.59.0, `IronHive.Agent.Ironbees` 0.58.0 -> 0.59.0, `IronHive.DeepResearch` 0.58.0 -> 0.59.0.
- Re-pinned sibling package(s) `Ironbees.Core` 0.27.0 -> 0.28.0, `LMSupply.Generator` 0.116.0 -> 0.117.0.
- Re-pinned sibling package(s) `IronHive.Agent` 0.59.0 -> 0.60.0, `IronHive.Agent.Ironbees` 0.59.0 -> 0.60.0, `IronHive.DeepResearch` 0.59.0 -> 0.60.0.
- Re-pinned sibling package(s) `LMSupply.Generator` 0.117.0 -> 0.117.1.
- Re-pinned sibling package(s) `LMSupply.Generator` 0.117.1 -> 0.118.0, `TokenMeter` 0.11.0 -> 0.12.0.
- Re-pinned sibling package(s) `IronHive.Agent` 0.60.0 -> 0.60.1, `IronHive.Agent.Ironbees` 0.60.0 -> 0.60.1, `IronHive.DeepResearch` 0.60.0 -> 0.60.1.

## 0.57.0 — 2026-10-11

### Added
- **`tool_end` carries what the tool reported about its own work.** `ToolEndEvent.Stats` (optional, omitted when empty) holds the
  values a tool reported through IronHive.Agent's `ToolCallStats` during the call — items visited, bytes read, why it stopped —
  on both the arrived result and the turn's consolidated calls. They are never in `Output` and never sent to the model.
- **Rejected MCP plugin entries are logged at start-up.** An entry in `.ironhive/plugins.*` that cannot connect (no `command`/`url`,
  both without a `type`, an unknown `type`) is a warning naming the entry; an ignored key is an information line. The file may
  also be the `mcpServers` snippet an MCP server's documentation gives.

### Fixed
- **A tool call reported as it arrived is not relayed again from the turn record when the two records differ by value.** The
  server matches them by call id.

### Changed
- **The packages from this repository depend on each other at exactly the same version** (`[x.y.z]`), not a floor.
  A consumer that moves one of them while a family member it depends on resolves at an older version now gets restore warning NU1608 naming
  the pair (an error where warnings are errors) — before, the mixed versions restored silently and could fail at run time.
  A member that reaches you only through another package's floor is not covered: pin every member you load and move them together.

### Dependencies
- Re-pinned sibling package(s) `IronHive.Agent` 0.56.0 -> 0.57.0, `IronHive.Agent.Ironbees` 0.56.0 -> 0.57.0, `IronHive.DeepResearch` 0.56.0 -> 0.57.0.

## 0.56.0 — 2026-10-10

### Removed
- **Breaking: the `IronHive.Host.Exceptions` namespace is gone.** `IronHiveException`, `ConfigurationException`,
  `ProviderException`, `McpPluginException` and `SessionException` were never thrown by the host, and nothing used them.
  Migration: catch the exceptions the host actually throws (standard .NET exceptions such as `InvalidOperationException`),
  or define your own type if you threw these yourself.

### Changed
- **Breaking: a cancelled `run` exits 130 with `stop_reason` `cancelled` instead of exit 1 with `stop_reason` `error`.**
  The cancellation was reported as a failed run carrying the cancellation's message. The `--timeout` result (exit 2,
  `timeout`) is unchanged. Migration: a script that treated exit 1 as «cancelled» checks for exit 130 or `cancelled`.
- **Ctrl+C stops `run` and `run --server` instead of killing the process.** The first Ctrl+C cancels the run the way a
  caller's token does — a single run exits 130 (`cancelled`), a server stops reading and ends the turn in progress; a second
  Ctrl+C ends the process as before.

### Dependencies
- Re-pinned sibling package(s) `Ironbees.Core` 0.25.0 -> 0.26.0, `IronHive.Abstractions` 0.59.1 -> 0.60.0, `IronHive.Core` 0.59.1 -> 0.60.0, `IronHive.Extensions.AI` 0.59.1 -> 0.60.0, `IronHive.Providers.Anthropic` 0.59.1 -> 0.60.0, `IronHive.Providers.GoogleAI` 0.59.1 -> 0.60.0, `IronHive.Providers.OpenAI` 0.59.1 -> 0.60.0, `IronHive.Providers.OpenAI.Compatible` 0.59.1 -> 0.60.0.
- Re-pinned sibling package(s) `TokenMeter` 0.8.0 -> 0.9.0.
- Re-pinned sibling package(s) `TokenMeter` 0.9.0 -> 0.10.0.
- Re-pinned sibling package(s) `TokenMeter` 0.10.0 -> 0.11.0.
- Re-pinned sibling package(s) `Ironbees.Core` 0.26.0 -> 0.27.0, `IronHive.Abstractions` 0.60.0 -> 0.61.0, `IronHive.Agent` 0.55.1 -> 0.56.0, `IronHive.Agent.Ironbees` 0.55.1 -> 0.56.0, `IronHive.Core` 0.60.0 -> 0.61.0, `IronHive.DeepResearch` 0.55.1 -> 0.56.0, `IronHive.Extensions.AI` 0.60.0 -> 0.61.0, `IronHive.Providers.Anthropic` 0.60.0 -> 0.61.0, `IronHive.Providers.GoogleAI` 0.60.0 -> 0.61.0, `IronHive.Providers.OpenAI` 0.60.0 -> 0.61.0, `IronHive.Providers.OpenAI.Compatible` 0.60.0 -> 0.61.0.

## 0.55.0 — 2026-10-09

### Added
- **A failed turn says what kind of failure it was.** `ErrorEvent.Code` carries one of `ErrorCodes` (`context_limit`,
  `rate_limit`, `billing`, `auth`, `network`, `timeout`, `request_rejected`, `tool_execution`, `file_system`, `internal`,
  `unknown`; `unreadable_request` for a skipped request line) beside `Message`, so a client can retry, suggest a smaller
  request or count failures by cause without matching the sentence. The runners take the class from the agent's
  `IErrorRecoveryService`; set `ErrorClassifier` to pass the application's own (`run --server` passes its registered one).
  It is omitted from the JSON when null.
- **`StopReasons`** names the `TurnEndEvent.StopReason` values as constants, the way `ErrorCodes` does for errors.
- **A refused tool call says why.** `ToolEndEvent.Refusal` carries one of `ToolRefusalCodes` (`denied`, `rejected`,
  `timed_out`, …) for a call the agent refused or whose result it withheld, and is null when the tool ran.

### Changed
- **Breaking** — **a cancellation the client did not ask for is now a `timeout` error, and a client's cancel ends the turn
  with `StopReason` `cancelled`.** Before, both ended the same way: no `error` event and a `turn_end` with no stop reason,
  so a provider or stream timeout looked like the client's own cancel. Migration: a client that read «`turn_end` without
  `stop_reason` and no `error`» as «cancelled» reads `stop_reason == "cancelled"` instead.

### Dependencies
- IronHive.Agent / .Ironbees / IronHive.DeepResearch 0.55.0 → 0.55.1.

## 0.54.0 — 2026-10-09

### Added
- **An operator can bound one tool call: `chatBehavior.toolCallTimeoutSeconds`, or `run --tool-timeout <SECONDS>` for
  one run.** Past the limit the call is stopped and the model reads which tool ran out of time (so it can ask for less);
  the same slow call three times in a row ends the turn. An approval prompt in front of the call is not timed. Unset (the
  default) keeps no limit; zero or a negative value is refused when the client is created. Applies to the CLI and
  `run --server`.

### Dependencies
- Re-pinned sibling package(s) `IronHive.Abstractions` 0.58.0 -> 0.59.0, `IronHive.Agent` 0.53.0 -> 0.54.0, `IronHive.Agent.Ironbees` 0.53.0 -> 0.54.0, `IronHive.Core` 0.58.0 -> 0.59.0, `IronHive.DeepResearch` 0.53.0 -> 0.54.0, `IronHive.Extensions.AI` 0.58.0 -> 0.59.0, `IronHive.Providers.Anthropic` 0.58.0 -> 0.59.0, `IronHive.Providers.GoogleAI` 0.58.0 -> 0.59.0, `IronHive.Providers.OpenAI` 0.58.0 -> 0.59.0, `IronHive.Providers.OpenAI.Compatible` 0.58.0 -> 0.59.0.
- Re-pinned sibling package(s) `TokenMeter` 0.7.10 -> 0.8.0.
- Re-pinned sibling package(s) `IronHive.Abstractions` 0.59.0 -> 0.59.1, `IronHive.Core` 0.59.0 -> 0.59.1, `IronHive.Extensions.AI` 0.59.0 -> 0.59.1, `IronHive.Providers.Anthropic` 0.59.0 -> 0.59.1, `IronHive.Providers.GoogleAI` 0.59.0 -> 0.59.1, `IronHive.Providers.OpenAI` 0.59.0 -> 0.59.1, `IronHive.Providers.OpenAI.Compatible` 0.59.0 -> 0.59.1.
- Re-pinned sibling package(s) `IronHive.Agent` 0.54.0 -> 0.55.0, `IronHive.Agent.Ironbees` 0.54.0 -> 0.55.0, `IronHive.DeepResearch` 0.54.0 -> 0.55.0.

## 0.53.0 — 2026-10-09

### Added
- **A turn can carry system instructions apart from the user's text: `TurnOptions.Instructions` (`instructions` on the
  wire).** A client that sends its own directives beside text from someone untrusted no longer has to concatenate them
  into `Content`. They reach the model as `ChatOptions.Instructions` for that turn only — sent as system text with the
  agent's system prompt, never stored in the conversation history, not carried to the next turn. Blank instructions are
  the same as none. Existing clients are unaffected.

### Dependencies
- Re-pinned sibling package(s) `LMSupply.Generator` 0.113.0 -> 0.115.1.

## 0.52.0 — 2026-10-09

### Fixed
- **Settings in `config.yaml` are no longer lost or reset between the global and the project file.** The two files are now
  laid over each other as YAML trees and read once: a key the project file sets wins, a key it does not set keeps the
  global value. Before, a field-by-field merge reset every number and switch the project file did not mention (for example
  `compaction.targetRatio`, `ollama.enabled`) to its default, never read the `approval` section at all
  (`approval.timeoutSeconds` was always 300), and ignored a `skills` section without `roots`. `permissions`, `budget` and
  `skills` still replace as a whole when a file writes them. A key written with an empty value now counts as set.
- **`ironhive get` reads keys exactly as the loader does.** It matched case-insensitively, so `get openai.model` showed the
  value of a wrong-case `openAI:` section that the loader ignores.
- **`get`/`set`/`config`/`doctor` log config warnings through the application's logging.** They held a logger from the
  startup logger factory, which is disposed once the services are built.

### Changed
- **Loading warns about a config key the host does not read at any depth, not only a misspelled section.** A member such as
  `lmsupply.embedderModel` or `delegation.agents[0].bogus` was dropped without a word because the YAML reader ignores unmatched
  members; it is now logged as `Unknown config key '<path>' … ignored`. The keys of dictionary sections are data and are not
  checked. **Breaking**: `ConfigurationManager.FindUnknownTopLevelKeys` is renamed `FindUnknownKeys` and returns dotted paths.

### Removed
- **Breaking: the embedding and rerank providers, which nothing in the host used, are gone.** The CLI registered an
  `IEmbeddingProvider` and an `IRerankProvider` backed by LMSupply, but no tool, retriever or command ever resolved them —
  tool retrieval is keyword-based — and the GpuStack variants were never registered. Removed: `LMSupplyEmbeddingProvider`,
  `LMSupplyRerankProvider`, `GpuStackEmbeddingProvider`, `GpuStackRerankProvider`, the config keys
  `lmsupply.embedderModel`, `lmsupply.rerankerModel`, `gpuStack.embeddingModel`, `gpuStack.rerankModel` and the
  environment variables `GPUSTACK_EMBEDDING_MODEL` and `GPUSTACK_RERANK_MODEL`; the package no longer depends on
  `LMSupply.Embedder` or `LMSupply.Reranker`. Migration: delete those keys from `config.yaml` — loading now warns about each
  one (below); `ironhive set` rejects them.
- **Breaking: `ConfigWriter` is removed.** It wrote `.env` lines for dotted keys, but `ironhive set` writes `config.yaml`
  and no code called it.

### Dependencies
- Re-pinned sibling package(s) `LMSupply.Generator` 0.111.0 -> 0.113.0, `IronHive.Agent` 0.52.7 -> 0.53.0, `IronHive.Agent.Ironbees` 0.52.7 -> 0.53.0, `IronHive.DeepResearch` 0.52.7 -> 0.53.0, `Ironbees.Core` 0.24.6 -> 0.25.0.

## 0.51.2 — 2026-10-08

### Fixed
- **`run --server` answers while the client keeps its input open.** The stdio server handled no message until its standard
  input closed: `Console.In` reads synchronously even through `ReadLineAsync`, and the read loop ran inline, so after the
  first line it waited for the next one before any message was handled. A client that writes a message and waits for the
  answer — every interactive client — got none. The read loop now runs on its own task, and stopping the server no longer
  waits for a line that may never come.
- **A request may name its `type` after its other fields.** `{"id":"…","approved":true,"type":"hitl_response"}` was
  skipped as unreadable; JSON members are unordered, and a client writing from a dictionary sends them in any order.

## 0.51.1 — 2026-10-08

### Changed
- Re-pinned sibling package(s) `Ironbees.Core` 0.24.5 -> 0.24.6, `IronHive.Agent` 0.52.6 -> 0.52.7, `IronHive.Agent.Ironbees` 0.52.6 -> 0.52.7, `IronHive.DeepResearch` 0.52.6 -> 0.52.7, `TokenMeter` 0.7.9 -> 0.7.10. No source changes.

## 0.51.0 — 2026-10-08

### Added
- **The HTTP runner resumes a suspended approval turn too.** `AgentHttpRunner.ResumeTurn` runs before the inbox's
  messages, like `AgentServerRunner.ResumeTurn`, so a host that embeds the HTTP surface wires the same
  `SuspendedTurnResumer` (see «A wait outlives the process» in the README).

### Changed
- `ResumeTurn` runs once on both runners: the property is cleared when a run takes it, so a second `RunAsync` does not
  offer the settled waits again.
- Re-pinned sibling package(s) `IronHive.Agent` 0.52.5 -> 0.52.6, `IronHive.Agent.Ironbees` 0.52.5 -> 0.52.6, `IronHive.DeepResearch` 0.52.5 -> 0.52.6.

## 0.50.0 — 2026-10-08

### Added
- **A tool call waiting for a human approval survives a server restart.** With a recorded session
  (`run --server --session-id <ID>`) each asked call is written to the session before its `hitl_request` is sent (the call
  and an `approval_wait` entry) and settled when answered (`approval_closed`). A process that stops while a call waits
  leaves the turn suspended, not interrupted; the next `run --server` with the same `--session-id` sends the same
  `hitl_request` again (same `id`) before reading any message, runs the call through the session's tool pipeline once the
  client answers — the same gate, guards and tool as in a live turn — and the model finishes the turn. The approval timeout
  counts from the first request: an older wait resumes as a denial without asking.
- Library surface for hosts of their own: `HitlBridge.WaitLog` (`IApprovalWaitLog`, implemented by `SessionTurnRecorder`),
  `HitlBridge.ReofferAsync`, `HitlBridge.Preanswer`, `SessionTurnRecorder.RecordContinuationAsync` /
  `WriteResumedResultAsync`, `SuspendedTurnResumer.ResumeAsync`, `AgentServerRunner.ResumeTurn`,
  `CreatedAgentLoop.Pipeline`, and the transcript entries `ApprovalWaitEntry` / `ApprovalClosedEntry`.

### Fixed
- **Each tool call is written to a recorded session once.** The loop reports a call when its result arrives and again in the
  turn's final record (a different object), and the recorder wrote both — every call of a `run --server` session appeared
  twice in the transcript and in a restored history (since 0.49.0). It now goes by the call id.

### Changed
- **Breaking** — `ISessionManager` has three more members: `SaveApprovalWaitAsync`, `SaveApprovalClosedAsync`,
  `GetPendingApprovalsAsync`. Migration: an implementation of your own adds them (`SessionManager` has them).
- Restoring a session joins tool calls written one after another without results between them into one assistant message,
  so a batch that waited for approval is answered together.
- **Server mode logs an unreadable request line by its error type, not its parser message.** A JSON parser message can
  quote what the sender wrote; the server's log now says only `JsonException`, and the sender still receives the full
  message on its own channel (the `error` event). A test over every shipped log template keeps user and model text out
  of log messages.
- Re-pinned sibling package(s) `LMSupply.Embedder` 0.110.0 -> 0.111.0, `LMSupply.Generator` 0.110.0 -> 0.111.0, `LMSupply.Reranker` 0.110.0 -> 0.111.0.
- Re-pinned sibling package(s) `IronHive.Abstractions` 0.57.0 -> 0.58.0, `IronHive.Core` 0.57.0 -> 0.58.0, `IronHive.Extensions.AI` 0.57.0 -> 0.58.0, `IronHive.Providers.Anthropic` 0.57.0 -> 0.58.0, `IronHive.Providers.GoogleAI` 0.57.0 -> 0.58.0, `IronHive.Providers.OpenAI` 0.57.0 -> 0.58.0, `IronHive.Providers.OpenAI.Compatible` 0.57.0 -> 0.58.0.
- Re-pinned sibling package(s) `Ironbees.Core` 0.24.4 -> 0.24.5.
- Re-pinned sibling package(s) `IronHive.Agent` 0.52.4 -> 0.52.5, `IronHive.Agent.Ironbees` 0.52.4 -> 0.52.5, `IronHive.DeepResearch` 0.52.4 -> 0.52.5.

## 0.49.0 — 2026-10-07

### Changed
- **Breaking** — **a server-mode request line that is not a request no longer ends the server.** The stdio runner
  (`ironhive run --server`, `AgentServerRunner`) skips blank lines and answers an unreadable line (malformed JSON, unknown
  `type`, `null`) with an `error` event, then reads on; it ends only on a `shutdown` request or the end of its input.
  `AgentServerRunner.ReadNextRequestAsync` returns `ServerRequest` (not nullable), skips blank lines, and throws
  `JsonException` for an unreadable line. Migration: a client that ended a session by sending an empty line sends
  `{"type":"shutdown"}` or closes stdin.
- **Breaking** — **`AgentHttpRunner` reconnects when the inbox stream ends** without a `shutdown` request or the host is
  briefly unreachable (5xx, 408, 429, connection errors): exponential backoff (`InitialReconnectDelay`, `MaxReconnectDelay`),
  `Last-Event-ID` resume when the host sends `id:` lines, and a turn in progress keeps running. After
  `MaxReconnectAttempts` consecutive failures (default 10, about three minutes; `null` = never give up) `RunAsync` throws
  `HttpRequestException`; a host that refuses the session fails at once. Before, a dropped stream ended `RunAsync` as if the
  session were over. Migration: a host that ends a session — or stops — by closing the inbox stream now sends a `shutdown`
  request first (or answers the reconnect with 404/410); otherwise the agent keeps retrying until the limit.
- An unreadable inbox message is posted back as an `error` event instead of being written to stderr only.
- Re-pinned sibling package(s) `LMSupply.Embedder` 0.109.0 -> 0.110.0, `LMSupply.Generator` 0.109.0 -> 0.110.0, `LMSupply.Reranker` 0.109.0 -> 0.110.0.
- Re-pinned sibling package(s) `IronHive.Agent` 0.52.3 -> 0.52.4, `IronHive.Agent.Ironbees` 0.52.3 -> 0.52.4, `IronHive.DeepResearch` 0.52.3 -> 0.52.4.

### Added
- **`run --server --session-id <id>` resumes the session**: started again with the same ID (a restart, a moved
  container), the server restores the conversation and continues it. Each turn is written to the session transcript
  as it happens — the user message when the turn starts, each tool call when its result arrives, the assistant text
  when it ends; a turn cut short by an error or cancellation keeps what it wrote and is marked
  `[turn interrupted before it finished]`, so the resumed model knows it did not finish. Session IDs are letters,
  digits, `-` and `_` (at most 128).
- `ISessionManager.OpenSessionAsync(sessionId, projectPath, model)` — load-or-create under a given ID (**Breaking** for
  implementers of the interface). `SessionTurnRecorder` writes a streaming or completed turn to a session;
  `SaveTurnAsync` now uses it (tool calls keep their call IDs).
- `approval.timeoutSeconds` (default 300) — how long `run --server` waits for the client's `hitl_response`.
- `AgentHttpRunner` takes an optional `httpHandler` (`HttpMessageHandler`) for the connection to the host.

### Fixed
- **`--continue` and `--resume` restore the conversation.** The interactive CLI created a session per run but never
  wrote a turn to it, so resuming restored nothing; every turn (interactive, single prompt, JSON output) is now
  written. `SessionManager.LoadSessionAsync`/`DeleteSessionAsync` refuse an ID that is not a file-name segment
  (`../x`) with `ArgumentException`.
- **A turn waiting for approval no longer blocks the session when another message arrives first.** Both server runners
  waited for the running turn before reading past a second `user_message`, so the `hitl_response` behind it was never read
  and the approval timed out as a denial (and nothing else, `cancel` included, was read until then). Turns now run in
  order on their own task while the request loop keeps reading.

## 0.48.11 — 2026-10-07

### Changed
- Re-pinned sibling package(s) `Ironbees.Core` 0.24.3 -> 0.24.4, `IronHive.Abstractions` 0.56.0 -> 0.57.0, `IronHive.Agent` 0.52.2 -> 0.52.3, `IronHive.Agent.Ironbees` 0.52.2 -> 0.52.3, `IronHive.Core` 0.56.0 -> 0.57.0, `IronHive.DeepResearch` 0.52.2 -> 0.52.3, `IronHive.Extensions.AI` 0.56.0 -> 0.57.0, `IronHive.Providers.Anthropic` 0.56.0 -> 0.57.0, `IronHive.Providers.GoogleAI` 0.56.0 -> 0.57.0, `IronHive.Providers.OpenAI` 0.56.0 -> 0.57.0, `IronHive.Providers.OpenAI.Compatible` 0.56.0 -> 0.57.0. No source changes.

## 0.48.10 — 2026-10-07

### Fixed
- **A tool call whose arguments stream is started and logged once.** When the agent loop streams tool arguments
  (`AgentOptions.StreamToolArguments`), the server's `tool_start` event, the execution log and the CLI's tool lines now
  act on the complete call only; the argument fragments before it (`ToolCallChunk.IsComplete = false`) named the tool too,
  so each call was started twice and logged once with its arguments cut short.

## 0.48.9 — 2026-10-07

### Changed
- Re-pinned sibling package(s) `IronHive.Agent` 0.52.1 -> 0.52.2, `IronHive.Agent.Ironbees` 0.52.1 -> 0.52.2, `IronHive.DeepResearch` 0.52.1 -> 0.52.2. No source changes.

## 0.48.8 — 2026-10-07

### Changed
- Re-pinned sibling package(s) `Ironbees.Core` 0.24.2 -> 0.24.3, `IronHive.Abstractions` 0.55.1 -> 0.56.0, `IronHive.Agent` 0.51.1 -> 0.52.1, `IronHive.Agent.Ironbees` 0.51.1 -> 0.52.1, `IronHive.Core` 0.55.1 -> 0.56.0, `IronHive.DeepResearch` 0.51.1 -> 0.52.1, `IronHive.Extensions.AI` 0.55.1 -> 0.56.0, `IronHive.Providers.Anthropic` 0.55.1 -> 0.56.0, `IronHive.Providers.GoogleAI` 0.55.1 -> 0.56.0, `IronHive.Providers.OpenAI` 0.55.1 -> 0.56.0, `IronHive.Providers.OpenAI.Compatible` 0.55.1 -> 0.56.0, `LMSupply.Embedder` 0.108.0 -> 0.109.0, `LMSupply.Generator` 0.108.0 -> 0.109.0, `LMSupply.Reranker` 0.108.0 -> 0.109.0. No source changes.

## 0.48.7 — 2026-10-06

### Changed
- Re-pinned sibling package(s) `Ironbees.Core` 0.24.1 -> 0.24.2, `IronHive.Abstractions` 0.55.0 -> 0.55.1, `IronHive.Agent` 0.51.0 -> 0.51.1, `IronHive.Agent.Ironbees` 0.51.0 -> 0.51.1, `IronHive.Core` 0.55.0 -> 0.55.1, `IronHive.DeepResearch` 0.51.0 -> 0.51.1, `IronHive.Extensions.AI` 0.55.0 -> 0.55.1, `IronHive.Providers.Anthropic` 0.55.0 -> 0.55.1, `IronHive.Providers.GoogleAI` 0.55.0 -> 0.55.1, `IronHive.Providers.OpenAI` 0.55.0 -> 0.55.1, `IronHive.Providers.OpenAI.Compatible` 0.55.0 -> 0.55.1. No source changes.

## 0.48.6 — 2026-10-06

### Changed
- Re-pinned sibling package(s) `Ironbees.Core` 0.24.0 -> 0.24.1, `IronHive.Abstractions` 0.54.0 -> 0.55.0, `IronHive.Agent` 0.50.2 -> 0.51.0, `IronHive.Agent.Ironbees` 0.50.2 -> 0.51.0, `IronHive.Core` 0.54.0 -> 0.55.0, `IronHive.DeepResearch` 0.50.2 -> 0.51.0, `IronHive.Extensions.AI` 0.54.0 -> 0.55.0, `IronHive.Providers.Anthropic` 0.54.0 -> 0.55.0, `IronHive.Providers.GoogleAI` 0.54.0 -> 0.55.0, `IronHive.Providers.OpenAI` 0.54.0 -> 0.55.0, `IronHive.Providers.OpenAI.Compatible` 0.54.0 -> 0.55.0. No source changes.

## 0.48.5 — 2026-10-06

### Changed
- Re-pinned sibling package(s) `IronHive.Agent` 0.50.1 -> 0.50.2, `IronHive.Agent.Ironbees` 0.50.1 -> 0.50.2, `IronHive.DeepResearch` 0.50.1 -> 0.50.2, `LMSupply.Embedder` 0.107.0 -> 0.108.0, `LMSupply.Generator` 0.107.0 -> 0.108.0, `LMSupply.Reranker` 0.107.0 -> 0.108.0. No source changes.

## 0.48.4 — 2026-10-06

### Changed
- Re-pinned sibling package(s) `Ironbees.Core` 0.23.0 -> 0.24.0, `IronHive.Agent` 0.50.0 -> 0.50.1, `IronHive.Agent.Ironbees` 0.50.0 -> 0.50.1, `IronHive.DeepResearch` 0.50.0 -> 0.50.1. No source changes.

## 0.48.3 — 2026-10-06

### Changed
- Re-pinned sibling package(s) `Ironbees.Core` 0.22.1 -> 0.23.0, `IronHive.Abstractions` 0.53.1 -> 0.54.0, `IronHive.Agent` 0.49.2 -> 0.50.0, `IronHive.Agent.Ironbees` 0.49.2 -> 0.50.0, `IronHive.Core` 0.53.1 -> 0.54.0, `IronHive.DeepResearch` 0.49.2 -> 0.50.0, `IronHive.Extensions.AI` 0.53.1 -> 0.54.0, `IronHive.Providers.Anthropic` 0.53.1 -> 0.54.0, `IronHive.Providers.GoogleAI` 0.53.1 -> 0.54.0, `IronHive.Providers.OpenAI` 0.53.1 -> 0.54.0, `IronHive.Providers.OpenAI.Compatible` 0.53.1 -> 0.54.0, `LMSupply.Embedder` 0.106.1 -> 0.107.0, `LMSupply.Generator` 0.106.1 -> 0.107.0, `LMSupply.Reranker` 0.106.1 -> 0.107.0. No source changes.

## 0.48.2 — 2026-10-06

### Changed
- Re-pinned sibling package(s) `IronHive.Abstractions` 0.53.0 -> 0.53.1, `IronHive.Core` 0.53.0 -> 0.53.1, `IronHive.Extensions.AI` 0.53.0 -> 0.53.1, `IronHive.Providers.Anthropic` 0.53.0 -> 0.53.1, `IronHive.Providers.GoogleAI` 0.53.0 -> 0.53.1, `IronHive.Providers.OpenAI` 0.53.0 -> 0.53.1, `IronHive.Providers.OpenAI.Compatible` 0.53.0 -> 0.53.1, `LMSupply.Embedder` 0.106.0 -> 0.106.1, `LMSupply.Generator` 0.106.0 -> 0.106.1, `LMSupply.Reranker` 0.106.0 -> 0.106.1.
- Re-pinned sibling package(s) `Ironbees.Core` 0.22.0 -> 0.22.1.
- Re-pinned sibling package(s) `IronHive.Agent` 0.49.1 -> 0.49.2, `IronHive.Agent.Ironbees` 0.49.1 -> 0.49.2, `IronHive.DeepResearch` 0.49.1 -> 0.49.2.

### Fixed
- **Breaking** (released as a patch) — **cancelling a call now cancels it.** 4 method(s) that take a `CancellationToken` caught every exception to
  return a fallback (`null`, an empty result, a failure value) or to log and continue, and treated the caller's own
  cancellation the same way. They now let the caller's `OperationCanceledException` through; other failures behave
  as before. Affected: `doctor`, `update`, the Oops service and the chat client provider.
  Migration: code that relied on a cancelled call returning `null`, an empty result or a failure value now
  receives `OperationCanceledException` — catch it where a cancellation is expected.

## 0.48.1 — 2026-10-06

### Changed
- Re-pinned sibling package(s) `IronHive.Agent` 0.49.0 -> 0.49.1, `IronHive.Agent.Ironbees` 0.49.0 -> 0.49.1, `IronHive.DeepResearch` 0.49.0 -> 0.49.1. No source changes.

## 0.48.0 — 2026-10-06

### Changed
- **Breaking: `IUpdateService` reports a failed check or update by throwing.** Before, `CheckForUpdateAsync` returned
  `null` for a network error, an error status and an unusable release alike, and `UpdateAsync` caught every exception —
  cancellation included — into `UpdateResult { Success = false, Error = … }`. Now `CheckForUpdateAsync` returns the
  latest `UpdateInfo` or throws (`HttpRequestException` with the status, `InvalidOperationException` when no usable
  version is published), and `UpdateAsync` returns only what it installed; a cancelled update stops instead of reading
  as a failed one. `UpdateResult.Success` and `UpdateResult.Error` are removed, `UpdatedVersion` is now required, and the
  "already up to date" case is `UpdateResult.AlreadyUpToDate` (it was a success carrying the text in `Error`).
  Migration: wrap the calls in `try`/`catch` instead of testing `Success` or `null`.
- `ironhive update` and `ironhive --update` pass the command's cancellation to the update check and the install, and
  print the reason a check failed.

### Removed
- **Breaking:** the in-process long-term memory wiring, which nothing in the host ever read: `LongTermMemoryManager`,
  `LongTermMemoryOptions` and `AddIronHiveMemory()` (the CLI registered the MemoryIndexer stack with it, but no code
  resolved `ISessionMemoryService` or `IMemoryService`). The package no longer depends on `MemoryIndexer`,
  `MemoryIndexer.Sdk` or `IronHive.Agent.Memory`. Long-term memory for an agent comes from a memory MCP server; an
  embedder that wants it in process composes `IronHive.Agent.Memory` itself.

## 0.47.0 — 2026-10-06

### Removed
- **Breaking:** `IronHive.Host.Integration` — `CodeBeakerTools`, `ICodeExecutionProvider` (with `WebSocketCodeExecutionProvider`,
  `InMemoryCodeExecutionProvider` and their result types) and `MemoryIndexerTools`, `IMemoryToolsProvider` (with
  `InMemoryToolsProvider`, `MemorySearchOptions` and their result types). Nothing in the host registered or used them, no
  documentation described them, and the memory tools had no implementation beyond an in-memory stand-in. Memory for an
  agent is `IronHive.Agent.Memory`.

## 0.46.0 — 2026-10-06

### Fixed
- **oops snapshot commands no longer block a thread and can be cancelled.** `IOopsService.StartAsync`, `SaveAsync`,
  `UndoAsync`, `BackAsync`, `HistoryAsync`, `ChangesAsync`, `StatusAsync`, `StopAsync` and `CleanupAsync` returned a
  completed task after running the `oops` process synchronously, so a hung `oops` held the caller (an agent's file
  write) indefinitely. They now await the process and kill it when the token is cancelled.

### Changed
- **Breaking:** `IOopsService` (the methods above), `ISessionManager` (every method), `IExecutionLogger`
  (`BeginTurnAsync`, `ProcessChunkAsync`, `EndTurnAsync`), the `AgentLoopSessionExtensions` methods,
  `AgentServerRunner.WriteEventAsync` and `UpdateChecker.WaitForCheckAsync` take an optional `CancellationToken`, and the
  host passes the turn's token through. Callers compile unchanged; implementations of the interfaces add the parameter.

## 0.45.5 — 2026-10-06

### Changed
- Re-pinned sibling package(s) `Ironbees.Core` 0.21.18 -> 0.22.0, `IronHive.Abstractions` 0.52.0 -> 0.53.0, `IronHive.Agent` 0.48.4 -> 0.49.0, `IronHive.Agent.Ironbees` 0.48.4 -> 0.49.0, `IronHive.Agent.Memory` 0.48.4 -> 0.49.0, `IronHive.Core` 0.52.0 -> 0.53.0, `IronHive.DeepResearch` 0.48.4 -> 0.49.0, `IronHive.Extensions.AI` 0.52.0 -> 0.53.0, `IronHive.Providers.Anthropic` 0.52.0 -> 0.53.0, `IronHive.Providers.GoogleAI` 0.52.0 -> 0.53.0, `IronHive.Providers.OpenAI` 0.52.0 -> 0.53.0, `IronHive.Providers.OpenAI.Compatible` 0.52.0 -> 0.53.0. No source changes.

## 0.45.4 — 2026-10-05

### Changed
- Re-pinned sibling package(s) `IronHive.Agent` 0.48.3 -> 0.48.4, `IronHive.Agent.Ironbees` 0.48.3 -> 0.48.4, `IronHive.Agent.Memory` 0.48.3 -> 0.48.4, `IronHive.DeepResearch` 0.48.3 -> 0.48.4, `LMSupply.Embedder` 0.105.2 -> 0.106.0, `LMSupply.Generator` 0.105.2 -> 0.106.0, `LMSupply.Reranker` 0.105.2 -> 0.106.0, `MemoryIndexer` 0.24.0 -> 0.25.0, `MemoryIndexer.Sdk` 0.24.0 -> 0.25.0. No source changes.

## 0.45.3 — 2026-10-05

### Changed
- Re-pinned sibling package(s) `Ironbees.Core` 0.21.17 -> 0.21.18, `IronHive.Abstractions` 0.51.1 -> 0.52.0, `IronHive.Agent` 0.48.2 -> 0.48.3, `IronHive.Agent.Ironbees` 0.48.2 -> 0.48.3, `IronHive.Agent.Memory` 0.48.2 -> 0.48.3, `IronHive.Core` 0.51.1 -> 0.52.0, `IronHive.DeepResearch` 0.48.2 -> 0.48.3, `IronHive.Extensions.AI` 0.51.1 -> 0.52.0, `IronHive.Providers.Anthropic` 0.51.1 -> 0.52.0, `IronHive.Providers.GoogleAI` 0.51.1 -> 0.52.0, `IronHive.Providers.OpenAI` 0.51.1 -> 0.52.0, `IronHive.Providers.OpenAI.Compatible` 0.51.1 -> 0.52.0, `MemoryIndexer` 0.23.2 -> 0.24.0, `MemoryIndexer.Sdk` 0.23.2 -> 0.24.0. No source changes.

## 0.45.2 — 2026-10-05

### Changed
- Re-pinned sibling package(s) `Cronex.Net` 0.6.2 -> 0.7.0, `Cronex.Net.Hosting` 0.6.2 -> 0.7.0. No source changes.

## 0.45.1 — 2026-10-05

### Changed
- Re-pinned sibling package(s) `Ironbees.Core` 0.21.16 -> 0.21.17, `IronHive.Abstractions` 0.51.0 -> 0.51.1, `IronHive.Agent` 0.48.0 -> 0.48.2, `IronHive.Agent.Ironbees` 0.48.0 -> 0.48.2, `IronHive.Agent.Memory` 0.48.0 -> 0.48.2, `IronHive.Core` 0.51.0 -> 0.51.1, `IronHive.DeepResearch` 0.48.0 -> 0.48.2, `IronHive.Extensions.AI` 0.51.0 -> 0.51.1, `IronHive.Providers.Anthropic` 0.51.0 -> 0.51.1, `IronHive.Providers.GoogleAI` 0.51.0 -> 0.51.1, `IronHive.Providers.OpenAI` 0.51.0 -> 0.51.1, `IronHive.Providers.OpenAI.Compatible` 0.51.0 -> 0.51.1, `LMSupply.Embedder` 0.105.1 -> 0.105.2, `LMSupply.Generator` 0.105.1 -> 0.105.2, `LMSupply.Reranker` 0.105.1 -> 0.105.2, `MemoryIndexer` 0.23.1 -> 0.23.2, `MemoryIndexer.Sdk` 0.23.1 -> 0.23.2. No source changes.

## 0.45.0 — 2026-10-05

### Added
- **The `ollama` provider works.** Enabling it (`ollama.enabled: true` + `ollama.model`, or `OLLAMA_ENABLED`/`OLLAMA_MODEL`) used to stop the CLI with «temporarily unsupported»; it now registers on Ollama's OpenAI-compatible `/v1` surface (the endpoint may be given with or without `/v1`) and takes `carryToolImages` like `lmstudio`.
- **`streamIdleTimeoutSeconds` in every provider block the CLI wires** (`gpuStack`, `openai`, `anthropic`, `googleai`, `xai`, `ollama`, `lmstudio`) — how long a streaming answer may stay silent before the request ends with a «stream idle timeout». Unset keeps the previous behaviour (no limit); zero or negative is refused naming the key. Settable with `ironhive set <section>.streamIdleTimeoutSeconds <seconds>`; a project `config.yaml` overrides the global value per provider.

### Removed
- **Breaking: the `azureopenai` config section and the `AZURE_OPENAI_*` variables.** No Azure provider was ever registered from them — a config that set only Azure ran on the local LMSupply fallback without saying so, or stopped with «No API provider configured» when that was off. A config that still has the section now gets the unknown-key warning.
  Migration for code that reads the config: `IronHiveConfig.AzureOpenAI` and `AzureOpenAIConfig` are gone — delete the references (no provider was ever built from it, so a check on it never selected one).

## 0.44.2 — 2026-10-05

### Changed
- Re-pinned sibling package(s) `IronHive.Abstractions` 0.50.0 -> 0.51.0, `IronHive.Core` 0.50.0 -> 0.51.0, `IronHive.Extensions.AI` 0.50.0 -> 0.51.0, `IronHive.Providers.Anthropic` 0.50.0 -> 0.51.0, `IronHive.Providers.GoogleAI` 0.50.0 -> 0.51.0, `IronHive.Providers.OpenAI` 0.50.0 -> 0.51.0, `IronHive.Providers.OpenAI.Compatible` 0.50.0 -> 0.51.0, `LMSupply.Embedder` 0.105.0 -> 0.105.1, `LMSupply.Generator` 0.105.0 -> 0.105.1, `LMSupply.Reranker` 0.105.0 -> 0.105.1, `TokenMeter` 0.7.8 -> 0.7.9.
- Re-pinned sibling package(s) `Ironbees.Core` 0.21.15 -> 0.21.16, `MemoryIndexer` 0.23.0 -> 0.23.1, `MemoryIndexer.Sdk` 0.23.0 -> 0.23.1.
- Re-pinned sibling package(s) `IronHive.Agent` 0.47.0 -> 0.48.0, `IronHive.Agent.Ironbees` 0.47.0 -> 0.48.0, `IronHive.Agent.Memory` 0.47.0 -> 0.48.0, `IronHive.DeepResearch` 0.47.0 -> 0.48.0.

### Dependencies
- Microsoft.Extensions.AI 10.10.0, Microsoft.Extensions.AI.Abstractions 10.10.1, Microsoft.Extensions.AI.OpenAI 10.10.1, OpenAI 2.14.0.

## 0.44.1 — 2026-10-04

### Changed
- Re-pinned sibling package(s) `IronHive.Agent` 0.46.0 -> 0.47.0, `IronHive.Agent.Ironbees` 0.46.0 -> 0.47.0, `IronHive.Agent.Memory` 0.46.0 -> 0.47.0, `IronHive.DeepResearch` 0.46.0 -> 0.47.0, `MemoryIndexer` 0.22.0 -> 0.23.0, `MemoryIndexer.Sdk` 0.22.0 -> 0.23.0. No source changes.

## 0.44.0 — 2026-10-04

### Added
- **`run --json` lists every tool call with its outcome (`calls`).** Each entry has `tool`, `outcome` (`ok`, `failed`,
  `refused` or `unknown`), `refusal_kind` and the refusal's message, and the call's `arguments` cut to 300 characters.
  The tool's own result is not included. A run that ends as `tool_terminated` now says which call a guard refused and
  why. Before, it reported only a count.

## 0.43.0 — 2026-10-04

### Added
- **`chatBehavior.reasoningEffort` and `run --reasoning-effort`: how much the model reasons on every call.** `none`,
  `low`, `medium`, `high` or `extra_high`; unset sends nothing (the model's own default, which for a reasoning model can
  be tens of thousands of thinking tokens on one call). `none` turns thinking off; the other levels are requests a server
  may hold loosely. A server turn's `reasoning_effort` still replaces it for that turn. An unknown value fails when the
  loop is created and names the setting.

## 0.42.2 — 2026-10-04

### Changed
- Re-pinned sibling package(s) `IronHive.Agent` 0.45.1 -> 0.46.0, `IronHive.Agent.Ironbees` 0.45.1 -> 0.46.0, `IronHive.Agent.Memory` 0.45.1 -> 0.46.0, `IronHive.DeepResearch` 0.45.1 -> 0.46.0. No source changes.

## 0.42.1 — 2026-10-04

### Changed
- Re-pinned sibling package(s) `IronHive.Agent` 0.44.0 -> 0.45.1, `IronHive.Agent.Ironbees` 0.44.0 -> 0.45.1, `IronHive.Agent.Memory` 0.44.0 -> 0.45.1, `IronHive.DeepResearch` 0.44.0 -> 0.45.1, `LMSupply.Embedder` 0.104.0 -> 0.105.0, `LMSupply.Generator` 0.104.0 -> 0.105.0, `LMSupply.Reranker` 0.104.0 -> 0.105.0. No source changes.

## 0.42.0 — 2026-10-04

### Added
- **`chatBehavior.maxOutputTokens` and `run --max-output-tokens <N>`: the output-token cap per model call is configurable.**
  It was a fixed 4096 in the CLI. A reasoning model spends part of the cap on its thinking, so a turn could end at
  `output_limit` with no answer; raise it (e.g. 16384) within what the server allows. The default stays 4096.

## 0.41.0 — 2026-10-04

### Added
- **`ironhive run --json` says how the turn ended: `stop_reason`, `duration_ms`, `tool_calls`, `refused_tool_calls`,
  `failed_tool_calls`**, beside `content`, `thinking` and `usage`. A failure — also one before the turn starts, such as
  a provider that cannot be created — is a JSON document (`error`, `stop_reason: "error"`) instead of plain text.
- **`run --max-iterations <N>` and `run --timeout <SECONDS>`.** The cap overrides `chatBehavior.maximumIterationsPerRequest`
  for the run; a run past its timeout stops with `stop_reason: "timeout"`.

### Changed
- **Breaking (scripts that read `run`'s exit code):** a turn that did not complete now exits **2** (iteration cap, output
  limit, a guard that ended the turn, or `--timeout`), and **3** when the content filter stopped it. Both were 0. An error
  is still 1.
- Configuration warnings logged while the CLI starts go to stderr, so they no longer land in the middle of `run --json`
  or `run --server` output.

### Fixed
- **A `run` cut off at its iteration cap reports `step_limit` (exit 2) and the tool calls that ran.** It read as
  `completed` with no tool calls: at the cap the model is asked once more without tools, and an answer that was then
  continued lost the turn's tool rounds — and the continuation offered the tools again, so more calls ran unrecorded
  past the cap (IronHive.Agent 0.44.0, IndexThinking 0.24.1).

### Dependencies
- IronHive.Agent family 0.43.1 -> 0.44.0 (`ToolCallResult.RefusalKind`, step-limit classification); IndexThinking
  0.24.1 through it.

## 0.40.1 — 2026-10-04

### Changed
- Re-pinned sibling package(s) `Ironbees.Core` 0.21.14 -> 0.21.15, `IronHive.Abstractions` 0.49.0 -> 0.50.0, `IronHive.Agent` 0.43.0 -> 0.43.1, `IronHive.Agent.Ironbees` 0.43.0 -> 0.43.1, `IronHive.Agent.Memory` 0.43.0 -> 0.43.1, `IronHive.Core` 0.49.0 -> 0.50.0, `IronHive.DeepResearch` 0.43.0 -> 0.43.1, `IronHive.Extensions.AI` 0.49.0 -> 0.50.0, `IronHive.Providers.Anthropic` 0.49.0 -> 0.50.0, `IronHive.Providers.GoogleAI` 0.49.0 -> 0.50.0, `IronHive.Providers.OpenAI` 0.49.0 -> 0.50.0, `IronHive.Providers.OpenAI.Compatible` 0.49.0 -> 0.50.0, `LMSupply.Embedder` 0.103.0 -> 0.104.0, `LMSupply.Generator` 0.103.0 -> 0.104.0, `LMSupply.Reranker` 0.103.0 -> 0.104.0. No source changes.

## 0.40.0 — 2026-10-04

### Changed
- Re-pinned sibling package(s) `LMSupply.Embedder` 0.102.0 -> 0.103.0, `LMSupply.Generator` 0.102.0 -> 0.103.0, `LMSupply.Reranker` 0.102.0 -> 0.103.0.
- Re-pinned sibling package(s) `Ironbees.Core` 0.21.13 -> 0.21.14, `MemoryIndexer` 0.21.0 -> 0.22.0, `MemoryIndexer.Sdk` 0.21.0 -> 0.22.0.

### Added
- **`lmstudio.carryToolImages` and `gpuStack.carryToolImages`** (default off): an image a tool returns reaches a vision
  model behind a Chat Completions endpoint (IronHive 0.49.0 `CarryImageToolResultsAsUserMessage`). A Chat Completions
  tool message holds text only, so the image was replaced by a note; with the key on, the tool message names it and a
  user message after the tool results carries it. `ironhive set lmstudio.carryToolImages true`.

### Fixed
- **A tool result that is content (an MCP tool returning an image) reaches the local LMSupply model as its text with
  the image named**, not as the type name of a list.

### Dependencies
- IronHive 0.49.0, IronHive.Agent 0.43.0 (content tool results are counted, masked and recorded as text with the
  image named; `McpToolResult.Images`).

## 0.39.7 — 2026-10-04

### Changed
- Re-pinned sibling package(s) `IronHive.Agent` 0.42.4 -> 0.42.5, `IronHive.Agent.Ironbees` 0.42.4 -> 0.42.5, `IronHive.Agent.Memory` 0.42.4 -> 0.42.5, `IronHive.DeepResearch` 0.42.4 -> 0.42.5, `LMSupply.Embedder` 0.101.0 -> 0.102.0, `LMSupply.Generator` 0.101.0 -> 0.102.0, `LMSupply.Reranker` 0.101.0 -> 0.102.0. No source changes.

## 0.39.6 — 2026-10-03

### Changed
- Re-pinned sibling package(s) `IronHive.Agent` 0.42.3 -> 0.42.4, `IronHive.Agent.Ironbees` 0.42.3 -> 0.42.4, `IronHive.Agent.Memory` 0.42.3 -> 0.42.4, `IronHive.DeepResearch` 0.42.3 -> 0.42.4, `LMSupply.Embedder` 0.100.0 -> 0.101.0, `LMSupply.Generator` 0.100.0 -> 0.101.0, `LMSupply.Reranker` 0.100.0 -> 0.101.0. No source changes.

## 0.39.5 — 2026-10-03

### Changed
- Re-pinned sibling package(s) `IronHive.Agent` 0.42.2 -> 0.42.3, `IronHive.Agent.Ironbees` 0.42.2 -> 0.42.3, `IronHive.Agent.Memory` 0.42.2 -> 0.42.3, `IronHive.DeepResearch` 0.42.2 -> 0.42.3, `LMSupply.Embedder` 0.99.0 -> 0.100.0, `LMSupply.Generator` 0.99.0 -> 0.100.0, `LMSupply.Reranker` 0.99.0 -> 0.100.0. No source changes.

## 0.39.4 — 2026-10-03

### Changed
- Re-pinned sibling package(s) `IronHive.Agent` 0.42.1 -> 0.42.2, `IronHive.Agent.Ironbees` 0.42.1 -> 0.42.2, `IronHive.Agent.Memory` 0.42.1 -> 0.42.2, `IronHive.DeepResearch` 0.42.1 -> 0.42.2. No source changes.

## 0.39.3 — 2026-10-03

### Changed
- Re-pinned sibling package(s) `LMSupply.Embedder` 0.98.2 -> 0.99.0, `LMSupply.Generator` 0.98.2 -> 0.99.0, `LMSupply.Reranker` 0.98.2 -> 0.99.0. No source changes.

## 0.39.2 — 2026-10-03

### Changed
- Re-pinned sibling package(s) `IronHive.Agent` 0.42.0 -> 0.42.1, `IronHive.Agent.Ironbees` 0.42.0 -> 0.42.1, `IronHive.Agent.Memory` 0.42.0 -> 0.42.1, `IronHive.DeepResearch` 0.42.0 -> 0.42.1. No source changes.

## 0.39.1 — 2026-10-03

### Fixed
- **An embedder that registers skills gets the tool to read them.** With `services.AddAgentSkills(...)` and `AddIronHive(...)`, the skills' names and descriptions reached the instructions but the loop had no `load_skill` tool, so the model was told about skills it could not open (the CLI loop factory added the tool; the library path did not). `AddIronHive` now adds `SkillsLoader.LoadTool` to `options.Tools` when skills are registered and at least one was found, and leaves the list alone when it already carries `load_skill`.

## 0.39.0 — 2026-10-03

### Changed
- **A CLI or server turn ends when the model keeps re-reading content it already has** (IronHive.Agent 0.42.0 `RepeatedResultGuardMiddleware`, in the CLI's tool pipeline): the same tool returning the same result on a third separate visit ends the turn on a `RepeatedResult` refusal that names the cause — usually a working set larger than `compaction.observationMaskingProtectedTokens` — instead of re-reading in rotation until the step limit or answering from memory.
- **`compaction.observationMaskingProtectedRounds` is replaced by `observationMaskingProtectedTokens`** (IronHive.Agent 0.42.0): masking inside one turn now keeps the recent tool results that fit a token budget instead of the last N rounds, so short results (a write answering "ok") no longer push out the reads before them, and a masked result names the call that produced it so the model can call it again. **Breaking** — **Migration:** replace `observationMaskingProtectedRounds: N` with `observationMaskingProtectedTokens:` set to the room you want for recent results (for example a quarter of the model's window, or 8000).
- **The CLI's context-window guard measures Korean, Japanese and Chinese text at its own density.** `TokenBudgetChatClient` estimated four characters per token for every script and counted a message's text twice; it now uses the agent's `ContextTokenCounter`, so a CJK history that would overflow the window is stopped before the request instead of slipping past the guard.
- **A built-in tool that fails now ends a request that keeps failing the same way** (IronHive.Agent 0.42.0): the agent's file, shell and todo tools, and the host's `WebSearch`, `ExploreSite` and `DeepResearch`, throw on failure instead of returning "Error…" text, so the repeated-error guard sees the failure. The model still reads why: the agent's `UseToolInvocationPipeline` now sends a failing tool's message by default, so the CLI no longer sets `IncludeDetailedErrors` itself. **Breaking** for code that calls `WebSearchTool`/`DeepResearchTool` directly and reads an "Error…" result — catch the exception instead.
- README: a delegated agent's `agent.yaml` needs a `model:` section; leaving `deployment` out runs it on the session's model.
- Re-pinned sibling package(s) `IronHive.Agent`, `IronHive.Agent.Ironbees`, `IronHive.Agent.Memory`, `IronHive.DeepResearch` 0.41.0 -> 0.42.0.
- Re-pinned sibling package(s) `IronHive.Abstractions` 0.47.0 -> 0.48.0, `IronHive.Core` 0.47.0 -> 0.48.0, `IronHive.Extensions.AI` 0.47.0 -> 0.48.0, `IronHive.Providers.Anthropic` 0.47.0 -> 0.48.0, `IronHive.Providers.GoogleAI` 0.47.0 -> 0.48.0, `IronHive.Providers.OpenAI` 0.47.0 -> 0.48.0, `IronHive.Providers.OpenAI.Compatible` 0.47.0 -> 0.48.0.
- Re-pinned sibling package(s) `Ironbees.Core` 0.21.12 -> 0.21.13.

## 0.38.3 — 2026-10-03

### Changed
- **A CLI turn stuck re-issuing a refused tool call now ends** (IronHive.Agent 0.41.0 `MaxRefusedRepeats`, default 2): the second refusal in a row of the same call ends the request on that refusal instead of running to the step limit.
- Re-pinned sibling package(s) `IronHive.Agent` 0.40.0 -> 0.41.0, `IronHive.Agent.Ironbees` 0.40.0 -> 0.41.0, `IronHive.Agent.Memory` 0.40.0 -> 0.41.0, `IronHive.DeepResearch` 0.40.0 -> 0.41.0. No source changes.

## 0.38.2 — 2026-10-02

### Changed
- Re-pinned sibling package(s) `IronHive.Agent` 0.39.1 -> 0.40.0, `IronHive.Agent.Ironbees` 0.39.1 -> 0.40.0, `IronHive.Agent.Memory` 0.39.1 -> 0.40.0, `IronHive.DeepResearch` 0.39.1 -> 0.40.0. No source changes.

## 0.38.1 — 2026-10-02

### Changed
- Re-pinned sibling package(s) `Ironbees.Core` 0.21.11 -> 0.21.12, `IronHive.Abstractions` 0.46.1 -> 0.47.0, `IronHive.Agent` 0.39.0 -> 0.39.1, `IronHive.Agent.Ironbees` 0.39.0 -> 0.39.1, `IronHive.Agent.Memory` 0.39.0 -> 0.39.1, `IronHive.Core` 0.46.1 -> 0.47.0, `IronHive.DeepResearch` 0.39.0 -> 0.39.1, `IronHive.Extensions.AI` 0.46.1 -> 0.47.0, `IronHive.Providers.Anthropic` 0.46.1 -> 0.47.0, `IronHive.Providers.GoogleAI` 0.46.1 -> 0.47.0, `IronHive.Providers.OpenAI` 0.46.1 -> 0.47.0, `IronHive.Providers.OpenAI.Compatible` 0.46.1 -> 0.47.0, `MemoryIndexer` 0.20.3 -> 0.21.0, `MemoryIndexer.Sdk` 0.20.3 -> 0.21.0. No source changes.

## 0.38.0 — 2026-10-02

### Added
- **`toolRetrieval.stickyChangeScore`** — with `stickyToolLimit` on, the score a scored tool the held set lacks must
  reach before it may change the set (unset = the IronHive.Agent 0.39.0 default, 0.7). A generic follow-up no longer
  changes the set — and re-reads the whole prompt on a hybrid-memory local model — for its best but weak match.

### Changed
- Re-pinned sibling package(s) `IronHive.Agent` · `IronHive.Agent.Ironbees` · `IronHive.Agent.Memory` · `IronHive.DeepResearch` 0.38.0 -> 0.39.0.

## 0.37.0 — 2026-10-02

### Changed
- Re-pinned sibling package(s) `IronHive.Agent` 0.37.0 -> 0.38.0, `IronHive.Agent.Ironbees` 0.37.0 -> 0.38.0, `IronHive.Agent.Memory` 0.37.0 -> 0.38.0, `IronHive.DeepResearch` 0.37.0 -> 0.38.0.

### Added
- **`delegation:` — Ironbees named agents as tools.** Each agent listed under `delegation.agents` (an
  `agents/<name>/agent.yaml` + `system-prompt.md` under `delegation.agentsDirectory`, default `agents` in the working
  directory) becomes a tool the working model can hand a sub-task to (`IronHive.Agent.Ironbees` `DelegationTools`).
  A delegated run calls its tools through the **session's own** tool pipeline — the same permission rules, planning mode
  and approval prompt, once per call — and its usage is charged to the session budget. `provider` / `model` choose the
  agent's model (unset: the model in its `agent.yaml`, else the session's); `maxDepth` / `maxConcurrent` bound nesting
  and fan-out. An agent that is not in the directory fails when the session starts, naming the path.

### Removed
- **Breaking: `IronbeesIntegrationExtensions.AddIronbeesOrchestration`.** It built a second service provider inside a
  factory, ran delegated tools through the container's pipeline instead of the session's (so a host's approval prompt
  was not asked), and blocked on asynchronous plugin loading. Use `delegation:` in `config.yaml`; an embedder that wants
  Ironbees in its own container calls `IronHive.Agent.Ironbees`'s `AddIronbees` directly.

## 0.36.3 — 2026-10-02

### Changed
- **`toolRetrieval.stickyToolLimit` now holds the tool set instead of growing it** (IronHive.Agent 0.37.0): a later
  request sends the same tools unchanged unless it needs one they lack, so the prompt cache survives; the README and
  the option's documentation say so.
- Re-pinned sibling package(s) `IronHive.Abstractions` 0.46.0 -> 0.46.1, `IronHive.Core` 0.46.0 -> 0.46.1, `IronHive.Extensions.AI` 0.46.0 -> 0.46.1, `IronHive.Providers.Anthropic` 0.46.0 -> 0.46.1, `IronHive.Providers.GoogleAI` 0.46.0 -> 0.46.1, `IronHive.Providers.OpenAI` 0.46.0 -> 0.46.1, `IronHive.Providers.OpenAI.Compatible` 0.46.0 -> 0.46.1.
- Re-pinned sibling package(s) `Ironbees.Core` 0.21.10 -> 0.21.11.
- Re-pinned sibling package(s) `IronHive.Agent` 0.36.2 -> 0.37.0, `IronHive.Agent.Ironbees` 0.36.2 -> 0.37.0, `IronHive.Agent.Memory` 0.36.2 -> 0.37.0, `IronHive.DeepResearch` 0.36.2 -> 0.37.0.

## 0.36.2 — 2026-10-02

### Changed
- Re-pinned sibling package(s) `LMSupply.Embedder` 0.98.1 -> 0.98.2, `LMSupply.Generator` 0.98.1 -> 0.98.2, `LMSupply.Reranker` 0.98.1 -> 0.98.2. No source changes.
- Re-pinned sibling package(s) `MemoryIndexer` 0.20.2 -> 0.20.3, `MemoryIndexer.Sdk` 0.20.2 -> 0.20.3.
- Re-pinned sibling package(s) `IronHive.Agent` 0.36.1 -> 0.36.2, `IronHive.Agent.Ironbees` 0.36.1 -> 0.36.2, `IronHive.Agent.Memory` 0.36.1 -> 0.36.2, `IronHive.DeepResearch` 0.36.1 -> 0.36.2.

## 0.36.1 — 2026-10-02

### Changed
- Re-pinned sibling package(s) `IronHive.Agent` 0.36.0 -> 0.36.1, `IronHive.Agent.Ironbees` 0.36.0 -> 0.36.1, `IronHive.Agent.Memory` 0.36.0 -> 0.36.1, `IronHive.DeepResearch` 0.36.0 -> 0.36.1. No source changes.

## 0.36.0 — 2026-10-02

### Added
- **`toolRetrieval.stickyToolLimit` — keep a local server's prompt cache across messages.** When above 0, tools a
  conversation already sent stay selected and go first in later requests, with newly selected tools after them, while
  the whole set fits the limit (over it the selection starts over). A prefix-cached server (llama-server, vLLM) then
  re-reads from the first new tool instead of the whole prompt on every message. Off by default.
- **`DeleteFile` and `MoveFile` in the built-in tool set** (from `IronHive.Agent` 0.36.0). An agent renaming a file no
  longer empties the old one with `WriteFile`. The default permissions ask before either (a move is judged as deleting
  its source and writing its destination); Planning mode leaves both out.

### Changed
- **Selected tools are sent ordinal by name** (from `IronHive.Agent` 0.36.0), so the same set always serialises the same
  way. Re-pinned `IronHive.Agent`, `IronHive.Agent.Ironbees`, `IronHive.Agent.Memory`, `IronHive.DeepResearch` 0.35.1 -> 0.36.0.

## 0.35.1 — 2026-10-02

### Changed
- Re-pinned sibling package(s) `Ironbees.Core` 0.21.9 -> 0.21.10, `IronHive.Abstractions` 0.45.4 -> 0.46.0, `IronHive.Agent` 0.34.2 -> 0.35.1, `IronHive.Agent.Ironbees` 0.34.2 -> 0.35.1, `IronHive.Agent.Memory` 0.34.2 -> 0.35.1, `IronHive.Core` 0.45.4 -> 0.46.0, `IronHive.DeepResearch` 0.34.2 -> 0.35.1, `IronHive.Extensions.AI` 0.45.4 -> 0.46.0, `IronHive.Providers.Anthropic` 0.45.4 -> 0.46.0, `IronHive.Providers.GoogleAI` 0.45.4 -> 0.46.0, `IronHive.Providers.OpenAI` 0.45.4 -> 0.46.0, `IronHive.Providers.OpenAI.Compatible` 0.45.4 -> 0.46.0, `LMSupply.Embedder` 0.98.0 -> 0.98.1, `LMSupply.Generator` 0.98.0 -> 0.98.1, `LMSupply.Reranker` 0.98.0 -> 0.98.1. No source changes.

## 0.35.0 — 2026-10-02

### Added
- **`toolRetrieval:` — send the model only the tools a request needs.** With `enabled: true`, CLI / `run --server` loops
  connect the agent's `KeywordToolRetriever`: each request carries the tools most relevant to the user's request (up to
  `maxTools`, plus `alwaysInclude`), instead of every built-in and MCP tool. Also `minRelevanceScore` and
  `minScoredSlots`. Off by default — turning it on changes which tools the model sees.

## 0.34.2 — 2026-10-02

### Changed
- Re-pinned sibling package(s) `IronHive.Agent` 0.34.1 -> 0.34.2, `IronHive.Agent.Ironbees` 0.34.1 -> 0.34.2, `IronHive.Agent.Memory` 0.34.1 -> 0.34.2, `IronHive.DeepResearch` 0.34.1 -> 0.34.2. No source changes.

## 0.34.1 — 2026-10-01

### Changed
- Re-pinned sibling package(s) `IronHive.Agent` 0.34.0 -> 0.34.1, `IronHive.Agent.Ironbees` 0.34.0 -> 0.34.1, `IronHive.Agent.Memory` 0.34.0 -> 0.34.1, `IronHive.DeepResearch` 0.34.0 -> 0.34.1. No source changes.

## 0.34.0 — 2026-10-01

### Added
- **AGENTS.md is read.** CLI and `run --server` loops add the AGENTS.md files that apply to their working directory —
  from the repository root down, root first so the nearest file wins — to the system instructions, re-read every turn.
  On by default; `agentsMd: { enabled: false }` turns it off, `maxCharacters` bounds it. Each server session reads its
  own working directory. Nothing above the repository root is read.

### Dependencies
- `IronHive.Agent` 0.33.0 -> 0.34.0 (`AgentsMdInstructions`).

## 0.33.0 — 2026-10-01

### Added
- **A usage budget per session**: the `budget` section of `config.yaml` (`maxSessionTokens`, `maxSessionCost` in USD priced
  from the TokenMeter catalog, `warningThreshold`, `stopOnLimit`). Each loop the host builds — one CLI session, one
  `run --server` session — gets its own limit, checked before every model call including each tool round; the call past
  it ends the turn with `UsageLimitExceededException`. Before, the host registered no limiter at all, so a limit could not
  be set. Loops now also carry the model id, so usage is priced.

### Dependencies
- `IronHive.Agent` 0.32.0 -> 0.33.0 (`UsageLimitChatClient`).

## 0.32.0 — 2026-10-01

### Added
- **`turn_end` says why the turn ended and how long it took**: `TurnEndEvent.StopReason` (`completed`, `output_limit`,
  `content_filter`, `tool_terminated`, `awaiting_host_tools`, `step_limit` — null when the turn failed or was
  cancelled), `DurationMs`, and `CachedInputTokens` (prompt-cache reads, when the provider reported them). Additive:
  existing fields and clients are unchanged.

### Changed
- Re-pinned `IronHive.Agent` / `.Agent.Ironbees` / `.Agent.Memory` / `IronHive.DeepResearch` 0.31.0 -> 0.32.0 (turn stop
  reasons, `MaxTurnDuration`).

## 0.31.3 — 2026-10-01

### Changed
- Re-pinned sibling package(s) `IronHive.Agent` 0.30.0 -> 0.31.0, `IronHive.Agent.Ironbees` 0.30.0 -> 0.31.0, `IronHive.Agent.Memory` 0.30.0 -> 0.31.0, `IronHive.DeepResearch` 0.30.0 -> 0.31.0. No source changes.

## 0.31.2 — 2026-10-01

### Changed
- Re-pinned sibling package(s) `IronHive.Agent` 0.29.0 -> 0.30.0, `IronHive.Agent.Ironbees` 0.29.0 -> 0.30.0, `IronHive.Agent.Memory` 0.29.0 -> 0.30.0, `IronHive.DeepResearch` 0.29.0 -> 0.30.0. No source changes.

## 0.31.1 — 2026-10-01

### Changed
- Re-pinned sibling package(s) `LMSupply.Embedder` 0.97.0 -> 0.98.0, `LMSupply.Generator` 0.97.0 -> 0.98.0, `LMSupply.Reranker` 0.97.0 -> 0.98.0. No source changes.

## 0.31.0 — 2026-10-01

### Added
- **`run --server` asks the client before an asked tool call runs.** An `Ask` verdict is sent as a `hitl_request` and the
  call waits for the matching `hitl_response` (before, it was always rejected because there was no terminal). The
  approver is `HitlBridge` (`IronHive.Host.Server`), an `IHumanApprovalService` that `AgentServerRunner` and
  `AgentHttpRunner` drive when given one (`hitlBridge:`): several requests can wait at once, each answered by its `id`;
  no answer within the timeout (5 minutes by default), a cancelled turn, a stopped runner or no runner at all is a
  rejection. The interactive CLI keeps asking on the terminal.
- **Protocol (additive):** `hitl_request` carries `tool_name`, `arguments`, `call_id` (matches the `tool_start`) and
  `level`; `hitl_response` carries `id`, `modified_arguments` and `always_approve`. A response without `id` still answers
  the only waiting request.

### Changed
- **Breaking: `AgentHttpRunner.WaitForHitlResponseAsync` and `ResolveHitl` are removed.** The runner routes every
  `hitl_response` to the `HitlBridge` it was given. Migration: pass `hitlBridge:` to the runner and give the same bridge
  to the approval gate as its approver, instead of wiring a wait/resolve pair yourself.
- **Planning mode is enforced in the CLI and `run --server`:** while planning, only read-only tools run
  (`IronHive.Agent` 0.29.0's gate).
- `IronHive.Agent` 0.28.0 → 0.29.0 (the tool-call policy; see its changelog).
- Re-pinned sibling package(s) `Ironbees.Core` 0.21.8 -> 0.21.9, `IronHive.Abstractions` 0.45.3 -> 0.45.4, `IronHive.Core` 0.45.3 -> 0.45.4, `IronHive.DeepResearch` 0.28.0 -> 0.29.0, `IronHive.Extensions.AI` 0.45.3 -> 0.45.4, `IronHive.Providers.Anthropic` 0.45.3 -> 0.45.4, `IronHive.Providers.GoogleAI` 0.45.3 -> 0.45.4, `IronHive.Providers.OpenAI` 0.45.3 -> 0.45.4, `IronHive.Providers.OpenAI.Compatible` 0.45.3 -> 0.45.4.

## 0.30.3 — 2026-10-01

### Changed
- Re-pinned sibling package(s) `LMSupply.Embedder` 0.96.0 -> 0.97.0, `LMSupply.Generator` 0.96.0 -> 0.97.0, `LMSupply.Reranker` 0.96.0 -> 0.97.0. No source changes.

## 0.30.2 — 2026-10-01

### Changed
- Re-pinned sibling package(s) `IronHive.Agent` 0.27.0 -> 0.28.0, `IronHive.Agent.Ironbees` 0.27.0 -> 0.28.0, `IronHive.Agent.Memory` 0.27.0 -> 0.28.0, `IronHive.DeepResearch` 0.27.0 -> 0.28.0. No source changes.

## 0.30.1 — 2026-09-30

### Changed
- Re-pinned sibling package(s) `LMSupply.Embedder` 0.95.0 -> 0.96.0, `LMSupply.Generator` 0.95.0 -> 0.96.0, `LMSupply.Reranker` 0.95.0 -> 0.96.0. No source changes.

## 0.30.0 — 2026-09-30

### Added
- **`ResilientArgumentsMiddleware`: the resilient tool-calling behaviour as a tool invocation pipeline step.** Add it
  last to a `ToolInvocationPipeline` (or register it with `AddToolInvocationMiddleware<ResilientArgumentsMiddleware>()`)
  and a call whose arguments do not fit the tool's parameters returns the same recovery directive
  `ResilientFunctionInvoker` returns. `ResilientFunctionInvoker.Create()` is unchanged for plain `UseFunctionInvocation`
  clients; both forms share one implementation.

### Changed
- **The CLI's and `run --server`'s tool calls run through IronHive.Agent's tool invocation pipeline**, in this order:
  the default loop guards, the permission gate (same rules and prompt as before), then the resilient-arguments step.
  What changes for the user:
  - a tool call whose arguments could not be parsed from the model's response is not run; the model reads the parse
    error and can re-issue it, and the user is not asked to approve it;
  - a fourth identical call in a row to the same tool (same arguments, the previous three succeeded) is not run; the
    model is told it already has that result. This also stops a model that keeps retrying with the same empty
    arguments;
  - the same tool failing with the same error three times in a row ends the turn with a readable message, instead of
    the model retrying until the turn aborts with an error.
- Re-pinned sibling package(s) `Cronex.Net` 0.6.1 -> 0.6.2, `Cronex.Net.Hosting` 0.6.1 -> 0.6.2, `Ironbees.Core` 0.21.7 -> 0.21.8, `IronHive.Abstractions` 0.45.2 -> 0.45.3, `IronHive.Core` 0.45.2 -> 0.45.3, `IronHive.Extensions.AI` 0.45.2 -> 0.45.3, `IronHive.Providers.Anthropic` 0.45.2 -> 0.45.3, `IronHive.Providers.GoogleAI` 0.45.2 -> 0.45.3, `IronHive.Providers.OpenAI` 0.45.2 -> 0.45.3, `IronHive.Providers.OpenAI.Compatible` 0.45.2 -> 0.45.3, `LMSupply.Embedder` 0.94.0 -> 0.95.0, `LMSupply.Generator` 0.94.0 -> 0.95.0, `LMSupply.Reranker` 0.94.0 -> 0.95.0, `MemoryIndexer` 0.20.1 -> 0.20.2, `MemoryIndexer.Sdk` 0.20.1 -> 0.20.2.

  `MaximumIterationsPerRequest`, `MaximumConsecutiveErrorsPerRequest` and detailed errors behave as before.

### Dependencies
- `IronHive.Agent`, `IronHive.Agent.Ironbees`, `IronHive.Agent.Memory`, `IronHive.DeepResearch` 0.26.0 -> 0.27.0.

## 0.29.15 — 2026-09-30

### Changed
- **Documentation: comments and XML docs describe behaviour without internal references.** The
  internal planning documents `CHARTER.md` and `docs/design/ironhive-integration-plan.md` were
  removed from the repository; the README describes the host's scope.
- Re-pinned sibling package(s) `IronHive.Abstractions` 0.45.1 -> 0.45.2, `IronHive.Core` 0.45.1 -> 0.45.2, `IronHive.Extensions.AI` 0.45.1 -> 0.45.2, `IronHive.Providers.Anthropic` 0.45.1 -> 0.45.2, `IronHive.Providers.GoogleAI` 0.45.1 -> 0.45.2, `IronHive.Providers.OpenAI` 0.45.1 -> 0.45.2, `IronHive.Providers.OpenAI.Compatible` 0.45.1 -> 0.45.2, `LMSupply.Embedder` 0.93.1 -> 0.94.0, `LMSupply.Generator` 0.93.1 -> 0.94.0, `LMSupply.Reranker` 0.93.1 -> 0.94.0, `WebLookup` 0.2.4 -> 0.3.0.
- Re-pinned sibling package(s) `Ironbees.Core` 0.21.6 -> 0.21.7.
- Re-pinned sibling package(s) `IronHive.Agent` 0.25.6 -> 0.26.0, `IronHive.Agent.Ironbees` 0.25.6 -> 0.26.0, `IronHive.Agent.Memory` 0.25.6 -> 0.26.0, `IronHive.DeepResearch` 0.25.6 -> 0.26.0.

## 0.29.14 — 2026-09-30

### Changed
- Re-pinned sibling package(s) `IronHive.Agent` 0.25.5 -> 0.25.6, `IronHive.Agent.Ironbees` 0.25.5 -> 0.25.6, `IronHive.Agent.Memory` 0.25.5 -> 0.25.6, `IronHive.DeepResearch` 0.25.5 -> 0.25.6, `WebLookup` 0.2.3 -> 0.2.4 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.29.13 — 2026-09-30

### Changed
- Re-pinned sibling package(s) `Ironbees.Core` 0.21.5 -> 0.21.6, `LMSupply.Embedder` 0.93.0 -> 0.93.1, `LMSupply.Generator` 0.93.0 -> 0.93.1, `LMSupply.Reranker` 0.93.0 -> 0.93.1, `MemoryIndexer` 0.20.0 -> 0.20.1, `MemoryIndexer.Sdk` 0.20.0 -> 0.20.1 — re-consumption of already-consumed iyulab packages. No source changes.
- Re-pinned sibling package(s) `IronHive.Agent` 0.25.4 -> 0.25.5, `IronHive.Agent.Ironbees` 0.25.4 -> 0.25.5, `IronHive.Agent.Memory` 0.25.4 -> 0.25.5, `IronHive.DeepResearch` 0.25.4 -> 0.25.5 — re-consumption of already-consumed iyulab packages.

## 0.29.12 — 2026-09-29

### Changed
- Re-pinned sibling package(s) `IronHive.Agent` 0.25.3 -> 0.25.4, `IronHive.Agent.Ironbees` 0.25.3 -> 0.25.4, `IronHive.Agent.Memory` 0.25.3 -> 0.25.4, `IronHive.DeepResearch` 0.25.3 -> 0.25.4 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.29.11 — 2026-09-29

### Changed
- Re-pinned sibling package(s) `LMSupply.Embedder` 0.92.1 -> 0.93.0, `LMSupply.Generator` 0.92.1 -> 0.93.0, `LMSupply.Reranker` 0.92.1 -> 0.93.0 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.29.10 — 2026-09-29

### Changed
- Re-pinned sibling package(s) `IronHive.Agent` 0.25.2 -> 0.25.3, `IronHive.Agent.Ironbees` 0.25.2 -> 0.25.3, `IronHive.Agent.Memory` 0.25.2 -> 0.25.3, `IronHive.DeepResearch` 0.25.2 -> 0.25.3, `LMSupply.Embedder` 0.92.0 -> 0.92.1, `LMSupply.Generator` 0.92.0 -> 0.92.1, `LMSupply.Reranker` 0.92.0 -> 0.92.1 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.29.9 — 2026-09-29

### Changed
- Re-pinned sibling package(s) `Ironbees.Core` 0.21.4 -> 0.21.5, `IronHive.Abstractions` 0.45.0 -> 0.45.1, `IronHive.Core` 0.45.0 -> 0.45.1, `IronHive.Extensions.AI` 0.45.0 -> 0.45.1, `IronHive.Providers.Anthropic` 0.45.0 -> 0.45.1, `IronHive.Providers.GoogleAI` 0.45.0 -> 0.45.1, `IronHive.Providers.OpenAI` 0.45.0 -> 0.45.1, `IronHive.Providers.OpenAI.Compatible` 0.45.0 -> 0.45.1, `LMSupply.Embedder` 0.91.0 -> 0.92.0, `LMSupply.Generator` 0.91.0 -> 0.92.0, `LMSupply.Reranker` 0.91.0 -> 0.92.0 — re-consumption of already-consumed iyulab packages. No source changes.
- Re-pinned sibling package(s) `IronHive.Agent` 0.25.1 -> 0.25.2, `IronHive.Agent.Ironbees` 0.25.1 -> 0.25.2, `IronHive.Agent.Memory` 0.25.1 -> 0.25.2, `IronHive.DeepResearch` 0.25.1 -> 0.25.2 — re-consumption of already-consumed iyulab packages.

## 0.29.8 — 2026-09-29

### Changed
- Re-pinned sibling package(s) `IronHive.Agent` 0.25.0 -> 0.25.1, `IronHive.Agent.Ironbees` 0.25.0 -> 0.25.1, `IronHive.Agent.Memory` 0.25.0 -> 0.25.1, `IronHive.DeepResearch` 0.25.0 -> 0.25.1 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.29.7 — 2026-09-29

### Changed
- Re-pinned sibling package(s) `LMSupply.Embedder` 0.90.0 -> 0.91.0, `LMSupply.Generator` 0.90.0 -> 0.91.0, `LMSupply.Reranker` 0.90.0 -> 0.91.0 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.29.6 — 2026-09-29

### Changed
- Re-pinned sibling package(s) `LMSupply.Embedder` 0.89.0 -> 0.90.0, `LMSupply.Generator` 0.89.0 -> 0.90.0, `LMSupply.Reranker` 0.89.0 -> 0.90.0 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.29.5 — 2026-09-29

### Changed
- Re-pinned sibling package(s) `IronHive.DeepResearch` 0.24.1 -> 0.25.0 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.29.4 — 2026-09-29

### Fixed

- **The `permissions` section of `config.yaml` applies.** It was merged and then replaced by the permission-file lookup even when
  the project had no permission file, so its rules never took effect. Now: the project's `.ironhive/permissions.*` when it exists,
  otherwise the `config.yaml` rules (global, then project), otherwise the built-in defaults. A section that sets only
  `defaultAction` or `readOnlyTools` now counts too.
- **`LMSUPPLY_ENABLED=false` keeps local inference off.** With no remote provider configured, the loader turned it back on.
- **A skills root written `~/…` is under the home directory.** It resolved to a directory literally named `~` under the working
  directory, so no global skills loaded.
- **`doctor` reports local-only inference as a passing check**, as the README describes, instead of a warning.
- **README:** the environment variables actually read, which surfaces install the token budget / resilient tool-calling /
  permission gate (CLI and `run --server`), `load_skill` for embedders, the `skills` config key, a CLI reference, and the
  `session_started` event.

### Dependencies

- IronHive.Agent 0.25.0.

## 0.29.3 — 2026-09-28

### Changed
- Re-pinned sibling package(s) `IronHive.Abstractions` 0.44.0 -> 0.45.0, `IronHive.Core` 0.44.0 -> 0.45.0, `IronHive.Extensions.AI` 0.44.0 -> 0.45.0, `IronHive.Providers.Anthropic` 0.44.0 -> 0.45.0, `IronHive.Providers.GoogleAI` 0.44.0 -> 0.45.0, `IronHive.Providers.OpenAI` 0.44.0 -> 0.45.0, `IronHive.Providers.OpenAI.Compatible` 0.44.0 -> 0.45.0 — re-consumption of already-consumed iyulab packages.
- Re-pinned sibling package(s) `Ironbees.Core` 0.21.3 -> 0.21.4 — re-consumption of already-consumed iyulab packages.
- Re-pinned sibling package(s) `IronHive.Agent` 0.24.0 -> 0.24.1, `IronHive.Agent.Ironbees` 0.24.0 -> 0.24.1, `IronHive.Agent.Memory` 0.24.0 -> 0.24.1, `IronHive.DeepResearch` 0.24.0 -> 0.24.1 — re-consumption of already-consumed iyulab packages.

### Fixed
- **The packages carry the README**, so their nuget.org page shows it.

## 0.29.2 — 2026-09-28

### Changed
- Re-pinned sibling package(s) `LMSupply.Embedder` 0.88.0 -> 0.89.0, `LMSupply.Generator` 0.88.0 -> 0.89.0, `LMSupply.Reranker` 0.88.0 -> 0.89.0 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.29.1 — 2026-09-28

### Changed
- Re-pinned sibling package(s) `MemoryIndexer` 0.19.17 -> 0.20.0, `MemoryIndexer.Sdk` 0.19.17 -> 0.20.0 — re-consumption of already-consumed iyulab packages.
- Re-pinned sibling package(s) `IronHive.Agent` 0.23.0 -> 0.24.0, `IronHive.Agent.Ironbees` 0.23.0 -> 0.24.0, `IronHive.Agent.Memory` 0.23.0 -> 0.24.0, `IronHive.DeepResearch` 0.23.0 -> 0.24.0 — re-consumption of already-consumed iyulab packages.

- **`compaction.toolSchemaCompression` is no longer read from the config file.** It never had an effect: the agent's
  `CompactionConfig` carried it and nothing applied it, and IronHive.Agent 0.24.0 removes it. A config file that still sets
  it loads as before; the key is ignored.

## 0.29.0 — 2026-09-28

### Changed
- Re-pinned sibling package(s) `IronHive.Abstractions` 0.43.1 -> 0.44.0, `IronHive.Core` 0.43.1 -> 0.44.0, `IronHive.Extensions.AI` 0.43.1 -> 0.44.0, `IronHive.Providers.Anthropic` 0.43.1 -> 0.44.0, `IronHive.Providers.GoogleAI` 0.43.1 -> 0.44.0, `IronHive.Providers.OpenAI` 0.43.1 -> 0.44.0, `IronHive.Providers.OpenAI.Compatible` 0.43.1 -> 0.44.0 — re-consumption of already-consumed iyulab packages.
- Re-pinned sibling package(s) `Ironbees.Core` 0.21.2 -> 0.21.3 — re-consumption of already-consumed iyulab packages.

### Fixed

- **`compaction.maxContextTokens` sizes the context window.** The host built its context manager by hand from the model
  name alone, so the setting was read from the config file and never used: a model the catalog does not know ran on an
  8192-token guess. The host now builds the manager with the agent's own builder, so the rest of the section applies too:
  `targetRatio`, `useAnchoredCompaction` / `useTokenBasedCompaction` / `thresholdPercentage`, and budgets clamped to the
  window. Without that clamp, the 40k `protectRecentTokens` default kept compaction from ever firing on a small window.

### Added

- **`compaction.compactOnOverflow`** (default `true`, from IronHive.Agent 0.23.0). When the window is not known, the host's
  loops compact when the server reports an overflow, and learn the window from it, instead of compacting against the guess.

## 0.28.2 — 2026-09-28

### Added

- **The CLI masks and compacts tool results on every tool round of a turn, not only before the first model call.** Its
  chat client pipeline now carries IronHive.Agent's `ToolRoundContextChatClient` inside function invocation; the loop
  binds its own `ContextManager` to it. With `compaction.observationMaskingProtectedRounds` set, a long single-message
  task keeps only its recent rounds' results at full size.
- `compaction.goalReminder` reaches host-built loops (`HostContextManagerFactory` and the config merge), for example to
  turn the reminder off.

## 0.28.1 — 2026-09-28

### Changed
- Re-pinned sibling package(s) `Ironbees.Core` 0.21.1 -> 0.21.2, `IronHive.Abstractions` 0.43.0 -> 0.43.1, `IronHive.Agent` 0.21.0 -> 0.22.0, `IronHive.Agent.Ironbees` 0.21.0 -> 0.22.0, `IronHive.Agent.Memory` 0.21.0 -> 0.22.0, `IronHive.Core` 0.43.0 -> 0.43.1, `IronHive.DeepResearch` 0.21.0 -> 0.22.0, `IronHive.Extensions.AI` 0.43.0 -> 0.43.1, `IronHive.Providers.Anthropic` 0.43.0 -> 0.43.1, `IronHive.Providers.GoogleAI` 0.43.0 -> 0.43.1, `IronHive.Providers.OpenAI` 0.43.0 -> 0.43.1, `IronHive.Providers.OpenAI.Compatible` 0.43.0 -> 0.43.1 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.28.0 — 2026-09-28

### Changed

- **Behaviour change — the `compaction` settings for tool results now take effect in host-built loops, with their
  documented defaults.** `HostContextManagerFactory` (used by the CLI and by `AddIronHive…` loop registration) built the
  loop's `ContextManager` without a tool-result compactor or an observation masker, so `EnableToolResultCompaction`,
  `MaxToolResultChars`, `EnableObservationMasking` and `ObservationMaskingProtectedTurns` were accepted and never applied.
  Both are now built from the config. Their defaults are on: a tool result over 30,000 characters is cut to its head
  and tail, and results longer than 200 characters older than the last 3 user turns are sent as placeholders. `History`
  keeps them in full. To keep the old behaviour, set `compaction.enableToolResultCompaction: false` and
  `compaction.enableObservationMasking: false`. The config merge also carries the new `ObservationMaskingProtectedRounds`
  (IronHive.Agent 0.21.0). Masking inside one turn also needs `ToolRoundContextChatClient` inside function invocation,
  which the CLI pipeline does not add yet.

## 0.27.10 — 2026-09-28

### Changed
- Re-pinned sibling package(s) `IronHive.Agent` 0.20.0 -> 0.21.0, `IronHive.Agent.Ironbees` 0.20.0 -> 0.21.0, `IronHive.Agent.Memory` 0.20.0 -> 0.21.0, `IronHive.DeepResearch` 0.20.0 -> 0.21.0 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.27.9 — 2026-09-28

### Changed
- Re-pinned sibling package(s) `IronHive.Abstractions` 0.42.0 -> 0.43.0, `IronHive.Core` 0.42.0 -> 0.43.0, `IronHive.Extensions.AI` 0.42.0 -> 0.43.0, `IronHive.Providers.Anthropic` 0.42.0 -> 0.43.0, `IronHive.Providers.GoogleAI` 0.42.0 -> 0.43.0, `IronHive.Providers.OpenAI` 0.42.0 -> 0.43.0, `IronHive.Providers.OpenAI.Compatible` 0.42.0 -> 0.43.0 — re-consumption of already-consumed iyulab packages.
- Re-pinned sibling package(s) `Ironbees.Core` 0.21.0 -> 0.21.1 — re-consumption of already-consumed iyulab packages.
- Re-pinned sibling package(s) `IronHive.Agent` 0.19.13 -> 0.20.0, `IronHive.Agent.Ironbees` 0.19.13 -> 0.20.0, `IronHive.Agent.Memory` 0.19.13 -> 0.20.0, `IronHive.DeepResearch` 0.19.13 -> 0.20.0 — re-consumption of already-consumed iyulab packages.

### Fixed

- **`LMSupplyChatClient` offers declaration-only tools to the model.** A tool created with
  `AIFunctionFactory.CreateDeclaration` (the host runs it) was dropped from the tool list sent to the local model.
  Every `AIFunctionDeclaration` in `ChatOptions.Tools` is now sent with its name, description and schema.

## 0.27.8

### Changed
- Re-pinned sibling package(s) `IronHive.Agent` 0.19.12 -> 0.19.13, `IronHive.Agent.Ironbees` 0.19.12 -> 0.19.13, `IronHive.Agent.Memory` 0.19.12 -> 0.19.13, `IronHive.DeepResearch` 0.19.12 -> 0.19.13, `LMSupply.Embedder` 0.87.0 -> 0.88.0, `LMSupply.Generator` 0.87.0 -> 0.88.0, `LMSupply.Reranker` 0.87.0 -> 0.88.0, `MemoryIndexer` 0.19.16 -> 0.19.17, `MemoryIndexer.Sdk` 0.19.16 -> 0.19.17 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.27.7

### Changed
- Re-pinned sibling package(s) `IronHive.Agent` 0.19.11 -> 0.19.12, `IronHive.Agent.Ironbees` 0.19.11 -> 0.19.12, `IronHive.Agent.Memory` 0.19.11 -> 0.19.12, `IronHive.DeepResearch` 0.19.11 -> 0.19.12, `MemoryIndexer` 0.19.15 -> 0.19.16, `MemoryIndexer.Sdk` 0.19.15 -> 0.19.16 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.27.6

### Changed
- Re-pinned sibling package(s) `LMSupply.Embedder` 0.86.0 -> 0.87.0, `LMSupply.Generator` 0.86.0 -> 0.87.0, `LMSupply.Reranker` 0.86.0 -> 0.87.0 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.27.5

### Changed
- Re-pinned sibling package(s) `IronHive.Agent` 0.19.10 -> 0.19.11, `IronHive.Agent.Ironbees` 0.19.10 -> 0.19.11, `IronHive.Agent.Memory` 0.19.10 -> 0.19.11, `IronHive.DeepResearch` 0.19.10 -> 0.19.11, `LMSupply.Embedder` 0.85.0 -> 0.86.0, `LMSupply.Generator` 0.85.0 -> 0.86.0, `LMSupply.Reranker` 0.85.0 -> 0.86.0, `MemoryIndexer` 0.19.14 -> 0.19.15, `MemoryIndexer.Sdk` 0.19.14 -> 0.19.15 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.27.4

### Changed
- Re-pinned sibling package(s) `IronHive.Agent` 0.19.9 -> 0.19.10, `IronHive.Agent.Ironbees` 0.19.9 -> 0.19.10, `IronHive.Agent.Memory` 0.19.9 -> 0.19.10, `IronHive.DeepResearch` 0.19.9 -> 0.19.10, `LMSupply.Embedder` 0.84.0 -> 0.85.0, `LMSupply.Generator` 0.84.0 -> 0.85.0, `LMSupply.Reranker` 0.84.0 -> 0.85.0, `MemoryIndexer` 0.19.13 -> 0.19.14, `MemoryIndexer.Sdk` 0.19.13 -> 0.19.14 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.27.3

### Changed
- Re-pinned sibling package(s) `IronHive.Agent` 0.19.8 -> 0.19.9, `IronHive.Agent.Ironbees` 0.19.8 -> 0.19.9, `IronHive.Agent.Memory` 0.19.8 -> 0.19.9, `IronHive.DeepResearch` 0.19.8 -> 0.19.9, `LMSupply.Embedder` 0.83.0 -> 0.84.0, `LMSupply.Generator` 0.83.0 -> 0.84.0, `LMSupply.Reranker` 0.83.0 -> 0.84.0, `MemoryIndexer` 0.19.12 -> 0.19.13, `MemoryIndexer.Sdk` 0.19.12 -> 0.19.13 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.27.2

### Changed
- Re-pinned sibling package(s) `IronHive.Agent` 0.19.7 -> 0.19.8, `IronHive.Agent.Ironbees` 0.19.7 -> 0.19.8, `IronHive.Agent.Memory` 0.19.7 -> 0.19.8, `IronHive.DeepResearch` 0.19.7 -> 0.19.8, `LMSupply.Embedder` 0.81.1 -> 0.83.0, `LMSupply.Generator` 0.81.1 -> 0.83.0, `LMSupply.Reranker` 0.81.1 -> 0.83.0, `MemoryIndexer` 0.19.11 -> 0.19.12, `MemoryIndexer.Sdk` 0.19.11 -> 0.19.12 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.27.1

### Changed
- Re-pinned sibling package(s) `Ironbees.Core` 0.20.4 -> 0.21.0, `IronHive.Agent` 0.19.6 -> 0.19.7, `IronHive.Agent.Ironbees` 0.19.6 -> 0.19.7, `IronHive.Agent.Memory` 0.19.6 -> 0.19.7, `IronHive.DeepResearch` 0.19.6 -> 0.19.7 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.27.0

### Dependencies
- IronHive 0.41.0 -> 0.42.0. `IronHive.Host` now also references `IronHive.Extensions.AI`, where IronHive 0.42.0 moved
  `ChatClientAdapter` (namespace `IronHive.Extensions.AI`). A host that used `IronHive.Core.Microsoft` types through
  this package's transitive `IronHive.Core` reference must switch that `using` — see IronHive 0.42.0's migration note.

## 0.26.4

### Changed
- Re-pinned sibling package(s) `IronHive.Agent` 0.19.5 -> 0.19.6, `IronHive.Agent.Ironbees` 0.19.5 -> 0.19.6, `IronHive.Agent.Memory` 0.19.5 -> 0.19.6, `IronHive.DeepResearch` 0.19.5 -> 0.19.6, `LMSupply.Embedder` 0.80.0 -> 0.81.1, `LMSupply.Generator` 0.80.0 -> 0.81.1, `LMSupply.Reranker` 0.80.0 -> 0.81.1, `MemoryIndexer` 0.19.10 -> 0.19.11, `MemoryIndexer.Sdk` 0.19.10 -> 0.19.11 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.26.3

### Changed
- Re-pinned sibling package(s) `IronHive.Agent` 0.19.4 -> 0.19.5, `IronHive.Agent.Ironbees` 0.19.4 -> 0.19.5, `IronHive.Agent.Memory` 0.19.4 -> 0.19.5, `IronHive.DeepResearch` 0.19.4 -> 0.19.5, `MemoryIndexer` 0.19.9 -> 0.19.10, `MemoryIndexer.Sdk` 0.19.9 -> 0.19.10 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.26.2

### Added
- **Usage from the local LMSupply model reports prompt tokens served from the server's cache.** `LMSupplyChatClient` sets `UsageDetails.CachedInputTokenCount`, on both the response and the streamed final update. The value comes from llama-server's timings, which LMSupply 0.80.0 exposes. Those tokens are still counted in `InputTokenCount`; they were not evaluated. The value is null when the backend reports no timings.

### Changed
- Re-pinned sibling package(s) `LMSupply.Embedder` 0.79.1 -> 0.80.0, `LMSupply.Generator` 0.79.1 -> 0.80.0, `LMSupply.Reranker` 0.79.1 -> 0.80.0.

## 0.26.1

### Changed
- Re-pinned sibling package(s) `Cronex.Net` 0.6.0 -> 0.6.1, `Cronex.Net.Hosting` 0.6.0 -> 0.6.1, `IronHive.Abstractions` 0.40.0 -> 0.41.0, `IronHive.Core` 0.40.0 -> 0.41.0, `IronHive.Providers.Anthropic` 0.40.0 -> 0.41.0, `IronHive.Providers.GoogleAI` 0.40.0 -> 0.41.0, `IronHive.Providers.OpenAI` 0.40.0 -> 0.41.0, `IronHive.Providers.OpenAI.Compatible` 0.40.0 -> 0.41.0, `LMSupply.Embedder` 0.79.0 -> 0.79.1, `LMSupply.Generator` 0.79.0 -> 0.79.1, `LMSupply.Reranker` 0.79.0 -> 0.79.1 — re-consumption of already-consumed iyulab packages.
- Re-pinned sibling package(s) `Ironbees.Core` 0.20.3 -> 0.20.4, `MemoryIndexer` 0.19.8 -> 0.19.9, `MemoryIndexer.Sdk` 0.19.8 -> 0.19.9 — re-consumption of already-consumed iyulab packages.
- Re-pinned sibling package(s) `IronHive.Agent` 0.19.3 -> 0.19.4, `IronHive.Agent.Ironbees` 0.19.3 -> 0.19.4, `IronHive.Agent.Memory` 0.19.3 -> 0.19.4, `IronHive.DeepResearch` 0.19.3 -> 0.19.4 — re-consumption of already-consumed iyulab packages.

### Fixed
- **A service provider disposed with `Dispose()` no longer throws when DeepResearch is enabled.** `DeepResearchTool` (a singleton) implemented only `IAsyncDisposable`, and a container or scope disposed with `Dispose()` throws on such a service ("type only implements IAsyncDisposable"); it now implements `IDisposable` too.

## 0.26.0

### Added
- **Streamed responses from a local LMSupply model report token usage.** The final update carries the backend's count (LMSupply 0.79.0, reasoning included) as a `UsageContent`, so `ToChatResponse()` has a `Usage`.

### Fixed
- **`LMSupplyChatClient.GetResponseAsync` dropped the backend's token usage and the model id.** The response now carries `Usage` (prompt, completion and total tokens) and `ModelId`; before, both were always null, so cost and budget tracking saw zero for local turns.

### Changed
- Re-pinned sibling package(s) `LMSupply.Embedder` 0.78.0 -> 0.79.0, `LMSupply.Generator` 0.78.0 -> 0.79.0, `LMSupply.Reranker` 0.78.0 -> 0.79.0.
- Re-pinned sibling package(s) `MemoryIndexer` 0.19.7 -> 0.19.8, `MemoryIndexer.Sdk` 0.19.7 -> 0.19.8 — re-consumption of already-consumed iyulab packages.
- Re-pinned sibling package(s) `IronHive.Agent` 0.19.2 -> 0.19.3, `IronHive.Agent.Ironbees` 0.19.2 -> 0.19.3, `IronHive.Agent.Memory` 0.19.2 -> 0.19.3, `IronHive.DeepResearch` 0.19.2 -> 0.19.3 — re-consumption of already-consumed iyulab packages.

## 0.25.4

### Changed
- Re-pinned sibling package(s) `IronHive.Abstractions` 0.39.0 -> 0.40.0, `IronHive.Core` 0.39.0 -> 0.40.0, `IronHive.Providers.Anthropic` 0.39.0 -> 0.40.0, `IronHive.Providers.GoogleAI` 0.39.0 -> 0.40.0, `IronHive.Providers.OpenAI` 0.39.0 -> 0.40.0, `IronHive.Providers.OpenAI.Compatible` 0.39.0 -> 0.40.0, `LMSupply.Embedder` 0.77.0 -> 0.78.0, `LMSupply.Generator` 0.77.0 -> 0.78.0, `LMSupply.Reranker` 0.77.0 -> 0.78.0 — re-consumption of already-consumed iyulab packages.
- Re-pinned sibling package(s) `Ironbees.Core` 0.20.2 -> 0.20.3, `MemoryIndexer` 0.19.6 -> 0.19.7, `MemoryIndexer.Sdk` 0.19.6 -> 0.19.7 — re-consumption of already-consumed iyulab packages.
- Re-pinned sibling package(s) `IronHive.Agent` 0.19.1 -> 0.19.2, `IronHive.Agent.Ironbees` 0.19.1 -> 0.19.2, `IronHive.Agent.Memory` 0.19.1 -> 0.19.2, `IronHive.DeepResearch` 0.19.1 -> 0.19.2 — re-consumption of already-consumed iyulab packages.

### Fixed
- **`ConfigurationManager(projectRoot:)` now reads `.ironhive/permissions.{yaml,yml,json}` from `projectRoot`**, like
  `.ironhive/config.yaml` and `.env`. It used to read the permission file from the process working directory, so a
  host that pinned `projectRoot` still picked up (or, since 0.25.2, failed to start on) a permission file wherever the
  process happened to run. Without `projectRoot` the working directory is still the project scope. The loaded
  `PermissionConfig.WorkingDirectory` is now `projectRoot`.

## 0.25.3

### Changed
- Re-pinned sibling package(s) `Ironbees.Core` 0.20.1 -> 0.20.2, `IronHive.Abstractions` 0.38.0 -> 0.39.0, `IronHive.Agent` 0.19.0 -> 0.19.1, `IronHive.Agent.Ironbees` 0.19.0 -> 0.19.1, `IronHive.Agent.Memory` 0.19.0 -> 0.19.1, `IronHive.Core` 0.38.0 -> 0.39.0, `IronHive.DeepResearch` 0.19.0 -> 0.19.1, `IronHive.Providers.Anthropic` 0.38.0 -> 0.39.0, `IronHive.Providers.GoogleAI` 0.38.0 -> 0.39.0, `IronHive.Providers.OpenAI` 0.38.0 -> 0.39.0, `IronHive.Providers.OpenAI.Compatible` 0.38.0 -> 0.39.0, `LMSupply.Embedder` 0.76.0 -> 0.77.0, `LMSupply.Generator` 0.76.0 -> 0.77.0, `LMSupply.Reranker` 0.76.0 -> 0.77.0, `MemoryIndexer` 0.19.5 -> 0.19.6, `MemoryIndexer.Sdk` 0.19.5 -> 0.19.6 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.25.2

### Changed
- **A permission file that cannot be read now stops the host at start**, naming the file (IronHive.Agent 0.19.0):
  `.ironhive/permissions.{yaml,yml,json}` that is malformed, misspells a section or key, or has an action other than
  `allow`/`deny`/`ask` used to fall back silently to the default rules, which allow more than a restrictive file would.
- References the new `IronHive.Agent.Memory` and `IronHive.Agent.Ironbees` packages (IronHive.Agent 0.19.0 split them out).
- Re-pinned sibling package(s) `Ironbees.Core` 0.19.4 -> 0.20.1, `IronHive.Abstractions` 0.37.0 -> 0.38.0, `IronHive.Agent` 0.17.1 -> 0.19.0, `IronHive.Core` 0.37.0 -> 0.38.0, `IronHive.DeepResearch` 0.17.1 -> 0.19.0, `IronHive.Providers.Anthropic` 0.37.0 -> 0.38.0, `IronHive.Providers.GoogleAI` 0.37.0 -> 0.38.0, `IronHive.Providers.OpenAI` 0.37.0 -> 0.38.0, `IronHive.Providers.OpenAI.Compatible` 0.37.0 -> 0.38.0, `LMSupply.Embedder` 0.75.0 -> 0.76.0, `LMSupply.Generator` 0.75.0 -> 0.76.0, `LMSupply.Reranker` 0.75.0 -> 0.76.0, `MemoryIndexer` 0.19.4 -> 0.19.5, `MemoryIndexer.Sdk` 0.19.4 -> 0.19.5 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.25.1

### Changed
- Re-pinned sibling package(s) `Ironbees.Core` 0.19.3 -> 0.19.4, `IronHive.Abstractions` 0.36.0 -> 0.37.0, `IronHive.Agent` 0.16.1 -> 0.17.1, `IronHive.Core` 0.36.0 -> 0.37.0, `IronHive.DeepResearch` 0.16.1 -> 0.17.1, `IronHive.Providers.Anthropic` 0.36.0 -> 0.37.0, `IronHive.Providers.GoogleAI` 0.36.0 -> 0.37.0, `IronHive.Providers.OpenAI` 0.36.0 -> 0.37.0, `IronHive.Providers.OpenAI.Compatible` 0.36.0 -> 0.37.0 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.25.0

### Added
- **`--output jsonl` writes a `tool_result` record when a tool finishes** (`id`, `name`, `success`, `result`; `id`
  pairs it with the `tool_call` record). Before, a JSON Lines reader saw a tool start and never what it returned.

### Changed
- **The server relays each tool's `tool_end` event as the tool finishes**, not when the turn ends. An outcome that
  never arrived on its own chunk (a chat client without function invocation, a permission refusal) is still relayed
  from the final turn record, once.
- Re-pinned sibling package(s) `Ironbees.Core` 0.19.2 -> 0.19.3, `IronHive.Abstractions` 0.35.0 -> 0.36.0, `IronHive.Agent` 0.15.10 -> 0.16.1, `IronHive.Core` 0.35.0 -> 0.36.0, `IronHive.DeepResearch` 0.15.10 -> 0.16.1, `IronHive.Providers.Anthropic` 0.35.0 -> 0.36.0, `IronHive.Providers.GoogleAI` 0.35.0 -> 0.36.0, `IronHive.Providers.OpenAI` 0.35.0 -> 0.36.0, `IronHive.Providers.OpenAI.Compatible` 0.35.0 -> 0.36.0, `LMSupply.Embedder` 0.74.0 -> 0.75.0, `LMSupply.Generator` 0.74.0 -> 0.75.0, `LMSupply.Reranker` 0.74.0 -> 0.75.0, `MemoryIndexer` 0.19.3 -> 0.19.4, `MemoryIndexer.Sdk` 0.19.3 -> 0.19.4 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.24.9

### Changed
- Re-pinned sibling package(s) `Ironbees.Core` 0.19.1 -> 0.19.2, `IronHive.Abstractions` 0.34.0 -> 0.35.0, `IronHive.Agent` 0.15.9 -> 0.15.10, `IronHive.Core` 0.34.0 -> 0.35.0, `IronHive.DeepResearch` 0.15.9 -> 0.15.10, `IronHive.Providers.Anthropic` 0.34.0 -> 0.35.0, `IronHive.Providers.GoogleAI` 0.34.0 -> 0.35.0, `IronHive.Providers.OpenAI` 0.34.0 -> 0.35.0, `IronHive.Providers.OpenAI.Compatible` 0.34.0 -> 0.35.0, `LMSupply.Embedder` 0.73.0 -> 0.74.0, `LMSupply.Generator` 0.73.0 -> 0.74.0, `LMSupply.Reranker` 0.73.0 -> 0.74.0, `MemoryIndexer` 0.19.2 -> 0.19.3, `MemoryIndexer.Sdk` 0.19.2 -> 0.19.3, `TokenMeter` 0.7.7 -> 0.7.8 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.24.8

### Changed
- Re-pinned sibling package(s) `Ironbees.Core` 0.19.0 -> 0.19.1, `IronHive.Agent` 0.15.8 -> 0.15.9, `IronHive.DeepResearch` 0.15.8 -> 0.15.9, `TokenMeter` 0.7.6 -> 0.7.7 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.24.7

### Changed
- Re-pinned sibling package(s) `Ironbees.Core` 0.18.0 -> 0.19.0, `IronHive.Abstractions` 0.33.1 -> 0.34.0, `IronHive.Agent` 0.15.7 -> 0.15.8, `IronHive.Core` 0.33.1 -> 0.34.0, `IronHive.DeepResearch` 0.15.7 -> 0.15.8, `IronHive.Providers.Anthropic` 0.33.1 -> 0.34.0, `IronHive.Providers.GoogleAI` 0.33.1 -> 0.34.0, `IronHive.Providers.OpenAI` 0.33.1 -> 0.34.0, `IronHive.Providers.OpenAI.Compatible` 0.33.1 -> 0.34.0, `LMSupply.Embedder` 0.72.1 -> 0.73.0, `LMSupply.Generator` 0.72.1 -> 0.73.0, `LMSupply.Reranker` 0.72.1 -> 0.73.0, `MemoryIndexer` 0.19.0 -> 0.19.2, `MemoryIndexer.Sdk` 0.19.0 -> 0.19.2, `TokenMeter` 0.7.5 -> 0.7.6 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.24.6

### Changed
- Re-pinned sibling package(s) `Ironbees.Core` 0.17.3 -> 0.18.0, `IronHive.Agent` 0.15.6 -> 0.15.7, `IronHive.DeepResearch` 0.15.6 -> 0.15.7, `MemoryIndexer` 0.18.5 -> 0.19.0, `MemoryIndexer.Sdk` 0.18.5 -> 0.19.0 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.24.5

### Changed
- Re-pinned sibling package(s) `IronHive.Agent` 0.15.4 -> 0.15.6, `IronHive.DeepResearch` 0.15.4 -> 0.15.6, `LMSupply.Embedder` 0.72.0 -> 0.72.1, `LMSupply.Generator` 0.72.0 -> 0.72.1, `LMSupply.Reranker` 0.72.0 -> 0.72.1, `MemoryIndexer` 0.18.4 -> 0.18.5, `MemoryIndexer.Sdk` 0.18.4 -> 0.18.5 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.24.4

### Changed
- Re-pinned sibling package(s) `Ironbees.Core` 0.17.2 -> 0.17.3, `IronHive.Abstractions` 0.33.0 -> 0.33.1, `IronHive.Agent` 0.15.3 -> 0.15.4, `IronHive.Core` 0.33.0 -> 0.33.1, `IronHive.DeepResearch` 0.15.3 -> 0.15.4, `IronHive.Providers.Anthropic` 0.33.0 -> 0.33.1, `IronHive.Providers.GoogleAI` 0.33.0 -> 0.33.1, `IronHive.Providers.OpenAI` 0.33.0 -> 0.33.1, `IronHive.Providers.OpenAI.Compatible` 0.33.0 -> 0.33.1 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.24.3

### Changed
- Re-pinned sibling package(s) `IronHive.Agent` 0.15.2 -> 0.15.3, `IronHive.DeepResearch` 0.15.2 -> 0.15.3, `LMSupply.Embedder` 0.71.0 -> 0.72.0, `LMSupply.Generator` 0.71.0 -> 0.72.0, `LMSupply.Reranker` 0.71.0 -> 0.72.0, `MemoryIndexer` 0.18.3 -> 0.18.4, `MemoryIndexer.Sdk` 0.18.3 -> 0.18.4 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.24.2

### Changed
- Re-pinned sibling package(s) `IronHive.Agent` 0.15.1 -> 0.15.2, `IronHive.DeepResearch` 0.15.1 -> 0.15.2 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.24.1

### Changed
- Re-pinned sibling package(s) `IronHive.Agent` 0.15.0 -> 0.15.1, `IronHive.DeepResearch` 0.15.0 -> 0.15.1, `LMSupply.Embedder` 0.70.0 -> 0.71.0, `LMSupply.Generator` 0.70.0 -> 0.71.0, `LMSupply.Reranker` 0.70.0 -> 0.71.0, `MemoryIndexer` 0.18.2 -> 0.18.3, `MemoryIndexer.Sdk` 0.18.2 -> 0.18.3 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.24.0

### Removed
- **Breaking — `IronHive.Host.Tools.ToolProvider`.** It was a second copy of the agent's file, search
  and shell tools that differed only in versioning its writes. The host now uses
  `IronHive.Agent.Tools.ToolProvider` and attaches versioning through the new
  `OopsFileWriteInterceptor`. Migration: construct `IronHive.Agent.Tools.ToolProvider(workingDirectory,
  new OopsFileWriteInterceptor(oopsService))`, or keep calling `BuiltInTools.GetAll(...)`, whose
  overloads, tool names, result messages and tool counts are unchanged.

### Added
- **Agent Skills in the host.** A `skills:` section in `config.yaml` (`roots`, `enabled`, `exclude`,
  `maxMetadataCharacters`, `acceptUnknownFields`) registers `IronHive.Agent`'s skills loader: the skills'
  name + description go into the system instructions of every loop the factory builds and a `load_skill`
  tool returns a body on demand, confined to the skill's directory. Relative roots resolve against the
  process working directory. An embedder registers the loader itself with `AddAgentSkills(config)`; the
  factory picks it up from the container. Nothing changes while no root is configured.
- **`FileToolOptions` reaches the built-in tools from the container.** Register one (`AllowedRoots`, and
  optionally a write interceptor) and `AgentLoopFactory` passes it to `BuiltInTools.GetAll`; versioning
  through the oops service stays attached unless the options bring their own interceptor. New overload
  `BuiltInTools.GetAll(workingDirectory, oopsService, webSearchTool, deepResearchTool, fileToolOptions)`.
- **The tools and the permission rules must share a working directory.** `AgentLoopFactory` now takes the
  `PermissionConfig` and refuses to build a loop whose tools work in one directory while the rules judge
  paths against another (`InvalidOperationException` naming both). Until now such a loop was built and a
  rule like `read: src/**` was matched against a path the tool never opened. The CLI's two directories are
  both the process working directory, so it is unaffected; an embedder that passed
  `AgentLoopFactoryOptions.WorkingDirectory` without moving `PermissionConfig.WorkingDirectory` now hears about it.
- **Instruction contributors reach the host's loops.** An `ISystemInstructionContributor` registered in
  the container adds its section after the system prompt — the host's default prompt stays, so adding
  one paragraph no longer means copying and maintaining all of it. Wired on both paths: the embedded
  `IAgentLoop` (`AddIronHive`) and the loops `AgentLoopFactory` builds. `HostContextManagerFactory.Create`
  takes the contributors as an optional third argument.
- `OopsFileWriteInterceptor` — records each edit, starts versioning a file that keeps being edited, and
  saves a snapshot after every write to a tracked file. `BuiltInTools.GetAll(workingDirectory, oopsService)`
  wires it up.

### Changed
- Re-pinned `IronHive.Agent` / `IronHive.DeepResearch` 0.14.6 -> 0.15.0 (the write interceptor lives there).
- Re-pinned sibling package(s) `LMSupply.Embedder` 0.69.0 -> 0.70.0, `LMSupply.Generator` 0.69.0 -> 0.70.0, `LMSupply.Reranker` 0.69.0 -> 0.70.0 — re-consumption of already-consumed iyulab packages. No source changes.
- Re-pinned sibling package(s) `MemoryIndexer` 0.18.1 -> 0.18.2, `MemoryIndexer.Sdk` 0.18.1 -> 0.18.2 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.23.7

### Changed
- Re-pinned sibling package(s) `IronHive.Agent` 0.14.5 -> 0.14.6, `IronHive.DeepResearch` 0.14.5 -> 0.14.6, `LMSupply.Embedder` 0.68.3 -> 0.69.0, `LMSupply.Generator` 0.68.3 -> 0.69.0, `LMSupply.Reranker` 0.68.3 -> 0.69.0, `MemoryIndexer` 0.18.0 -> 0.18.1, `MemoryIndexer.Sdk` 0.18.0 -> 0.18.1 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.23.6

### Changed
- Re-pinned sibling package(s) `IronHive.Agent` 0.14.4 -> 0.14.5, `IronHive.DeepResearch` 0.14.4 -> 0.14.5, `MemoryIndexer` 0.17.16 -> 0.18.0, `MemoryIndexer.Sdk` 0.17.16 -> 0.18.0 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.23.5

### Changed
- Re-pinned sibling package(s) `IronHive.Agent` 0.14.3 -> 0.14.4, `IronHive.DeepResearch` 0.14.3 -> 0.14.4 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.23.4

### Changed
- Re-pinned sibling package(s) `IronHive.Agent` 0.14.2 -> 0.14.3, `IronHive.DeepResearch` 0.14.2 -> 0.14.3 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.23.3

### Changed
- Re-pinned sibling package(s) `Ironbees.Core` 0.17.1 -> 0.17.2, `IronHive.Abstractions` 0.32.0 -> 0.33.0, `IronHive.Agent` 0.14.1 -> 0.14.2, `IronHive.Core` 0.32.0 -> 0.33.0, `IronHive.DeepResearch` 0.14.1 -> 0.14.2, `IronHive.Providers.Anthropic` 0.32.0 -> 0.33.0, `IronHive.Providers.GoogleAI` 0.32.0 -> 0.33.0, `IronHive.Providers.OpenAI` 0.32.0 -> 0.33.0, `IronHive.Providers.OpenAI.Compatible` 0.32.0 -> 0.33.0 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.23.2

### Changed
- Re-pinned sibling package(s) `Ironbees.Core` 0.16.0 -> 0.17.1, `IronHive.Abstractions` 0.31.0 -> 0.32.0, `IronHive.Agent` 0.14.0 -> 0.14.1, `IronHive.Core` 0.31.0 -> 0.32.0, `IronHive.DeepResearch` 0.14.0 -> 0.14.1, `IronHive.Providers.Anthropic` 0.31.0 -> 0.32.0, `IronHive.Providers.GoogleAI` 0.31.0 -> 0.32.0, `IronHive.Providers.OpenAI` 0.31.0 -> 0.32.0, `IronHive.Providers.OpenAI.Compatible` 0.31.0 -> 0.32.0 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.23.1

### Changed
- **The `deep_research` tool honours the host's `SufficiencyThreshold` and `MinSourcesBeforeReport`**, and its streaming run retries
  a search that found nothing (IronHive.DeepResearch 0.14.0). The tool no longer sets `ResearchRequest.OutputFormat`, which was
  removed because reports are always Markdown.
- Re-pinned sibling package(s) `Ironbees.Core` 0.15.0 -> 0.16.0 — re-consumption of already-consumed iyulab packages. No source changes.
- Re-pinned sibling package(s) `IronHive.Abstractions` 0.30.0 -> 0.31.0, `IronHive.Core` 0.30.0 -> 0.31.0, `IronHive.Providers.Anthropic` 0.30.0 -> 0.31.0, `IronHive.Providers.GoogleAI` 0.30.0 -> 0.31.0, `IronHive.Providers.OpenAI` 0.30.0 -> 0.31.0, `IronHive.Providers.OpenAI.Compatible` 0.30.0 -> 0.31.0 — re-consumption of already-consumed iyulab packages. No source changes.

### Fixed
- **`DeepResearch.MaxIterations` in the host config limits research iterations.** It was passed to
  `DeepResearchOptions.DefaultMaxIterations`, which nothing read, so every query ran up to the request default of 5 whatever the
  config said. It now sets the request's `MaxIterations`, which the depth still caps. The default (5) is unchanged.

### Dependencies
- `IronHive.Agent` 0.13.0 -> 0.14.0, `IronHive.DeepResearch` 0.13.0 -> 0.14.0.

## 0.23.0

### Fixed
- **A transient provider failure is retried once, and a usage limit registered as `IUsageLimiter` is enforced**,
  on every agent loop the host builds. The thinking loop the CLI always uses had neither. The CLI now registers
  a default `IErrorRecoveryService` (an embedder's own registration wins).
- **Anthropic calls from the CLI no longer fail with 404.** The provider was configured with a base URL that already
  ended in `/v1/`, and the SDK adds the versioned path itself, so every request went to `/v1/v1/messages`.

### Added
- **`advisor` config section** (`provider`, `model`, `maxCalls`). With a model set, every session's tools include an
  `advisor` tool that sends the conversation so far to that model and returns its review; it is allowed by the default
  permission rules (read-only) and shows up as an ordinary `tool_start`/`tool_end` on the server wire.

### Changed
- Re-pinned `IronHive.Agent` and `IronHive.DeepResearch` 0.12.12 -> 0.13.0, `Ironbees.Core` 0.14.12 -> 0.15.0.
- Re-pinned sibling package(s) `IronHive.Abstractions` 0.29.1 -> 0.29.2, `IronHive.Core` 0.29.1 -> 0.29.2, `IronHive.Providers.Anthropic` 0.29.1 -> 0.29.2, `IronHive.Providers.GoogleAI` 0.29.1 -> 0.29.2, `IronHive.Providers.OpenAI` 0.29.1 -> 0.29.2, `IronHive.Providers.OpenAI.Compatible` 0.29.1 -> 0.29.2 — re-consumption of already-consumed iyulab packages. No source changes.
- Re-pinned sibling package(s) `IronHive.Abstractions` 0.29.2 -> 0.30.0, `IronHive.Core` 0.29.2 -> 0.30.0, `IronHive.Providers.Anthropic` 0.29.2 -> 0.30.0, `IronHive.Providers.GoogleAI` 0.29.2 -> 0.30.0, `IronHive.Providers.OpenAI` 0.29.2 -> 0.30.0, `IronHive.Providers.OpenAI.Compatible` 0.29.2 -> 0.30.0 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.22.13

### Changed
- Re-pinned sibling package(s) `IronHive.Agent` 0.12.11 -> 0.12.12, `IronHive.DeepResearch` 0.12.11 -> 0.12.12, `LMSupply.Embedder` 0.68.2 -> 0.68.3, `LMSupply.Generator` 0.68.2 -> 0.68.3, `LMSupply.Reranker` 0.68.2 -> 0.68.3, `MemoryIndexer` 0.17.15 -> 0.17.16, `MemoryIndexer.Sdk` 0.17.15 -> 0.17.16 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.22.12

### Changed
- Re-pinned sibling package(s) `Ironbees.Core` 0.14.10 -> 0.14.12, `IronHive.Abstractions` 0.28.4 -> 0.29.1, `IronHive.Agent` 0.12.9 -> 0.12.11, `IronHive.Core` 0.28.4 -> 0.29.1, `IronHive.DeepResearch` 0.12.9 -> 0.12.11, `IronHive.Providers.Anthropic` 0.28.4 -> 0.29.1, `IronHive.Providers.GoogleAI` 0.28.4 -> 0.29.1, `IronHive.Providers.OpenAI` 0.28.4 -> 0.29.1, `IronHive.Providers.OpenAI.Compatible` 0.28.4 -> 0.29.1, `LMSupply.Embedder` 0.68.0 -> 0.68.2, `LMSupply.Generator` 0.68.0 -> 0.68.2, `LMSupply.Reranker` 0.68.0 -> 0.68.2, `MemoryIndexer` 0.17.13 -> 0.17.15, `MemoryIndexer.Sdk` 0.17.13 -> 0.17.15 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.22.11

### Changed
- Re-pinned sibling package(s) `Ironbees.Core` 0.14.9 -> 0.14.10, `IronHive.Abstractions` 0.28.2 -> 0.28.4, `IronHive.Agent` 0.12.8 -> 0.12.9, `IronHive.Core` 0.28.2 -> 0.28.4, `IronHive.DeepResearch` 0.12.8 -> 0.12.9, `IronHive.Providers.Anthropic` 0.28.2 -> 0.28.4, `IronHive.Providers.GoogleAI` 0.28.2 -> 0.28.4, `IronHive.Providers.OpenAI` 0.28.2 -> 0.28.4, `IronHive.Providers.OpenAI.Compatible` 0.28.2 -> 0.28.4, `LMSupply.Embedder` 0.67.0 -> 0.68.0, `LMSupply.Generator` 0.67.0 -> 0.68.0, `LMSupply.Reranker` 0.67.0 -> 0.68.0, `MemoryIndexer` 0.17.12 -> 0.17.13, `MemoryIndexer.Sdk` 0.17.12 -> 0.17.13 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.22.10

### Changed
- Re-pinned sibling package(s) `Ironbees.Core` 0.14.8 -> 0.14.9, `IronHive.Abstractions` 0.28.0 -> 0.28.2, `IronHive.Agent` 0.12.6 -> 0.12.8, `IronHive.Core` 0.28.0 -> 0.28.2, `IronHive.DeepResearch` 0.12.6 -> 0.12.8, `IronHive.Providers.Anthropic` 0.28.0 -> 0.28.2, `IronHive.Providers.GoogleAI` 0.28.0 -> 0.28.2, `IronHive.Providers.OpenAI` 0.28.0 -> 0.28.2, `IronHive.Providers.OpenAI.Compatible` 0.28.0 -> 0.28.2, `LMSupply.Embedder` 0.66.1 -> 0.67.0, `LMSupply.Generator` 0.66.1 -> 0.67.0, `LMSupply.Reranker` 0.66.1 -> 0.67.0, `MemoryIndexer` 0.17.11 -> 0.17.12, `MemoryIndexer.Sdk` 0.17.11 -> 0.17.12, `WebLookup` 0.2.2 -> 0.2.3 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.22.9

### Fixed
- The packages now ship their XML documentation file (`IronHive.Host`, `IronHive.Host.Protocol`, `IronHive.Cli`). `GenerateDocumentationFile` was never set, so every `///` doc was written but never delivered to a consumer. Generating it surfaced two `cref`s in `ChatBehaviorConfig` that did not resolve (`ResilientFunctionInvoker` lives in `IronHive.Host.Tools`); fixed. No code changes.

## 0.22.8

### Changed
- Re-pinned sibling package(s) `IronHive.Abstractions` 0.27.0 -> 0.28.0, `IronHive.Agent` 0.12.5 -> 0.12.6, `IronHive.Core` 0.27.0 -> 0.28.0, `IronHive.DeepResearch` 0.12.5 -> 0.12.6, `IronHive.Providers.Anthropic` 0.27.0 -> 0.28.0, `IronHive.Providers.GoogleAI` 0.27.0 -> 0.28.0, `IronHive.Providers.OpenAI` 0.27.0 -> 0.28.0, `IronHive.Providers.OpenAI.Compatible` 0.27.0 -> 0.28.0, `MemoryIndexer` 0.17.10 -> 0.17.11, `MemoryIndexer.Sdk` 0.17.10 -> 0.17.11, `WebLookup` 0.2.1 -> 0.2.2 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.22.7

### Changed
- Re-pinned sibling package(s) `Ironbees.Core` 0.14.6 -> 0.14.8, `IronHive.Agent` 0.12.4 -> 0.12.5, `IronHive.DeepResearch` 0.12.4 -> 0.12.5, `LMSupply.Embedder` 0.66.0 -> 0.66.1, `LMSupply.Generator` 0.66.0 -> 0.66.1, `LMSupply.Reranker` 0.66.0 -> 0.66.1, `MemoryIndexer` 0.17.9 -> 0.17.10, `MemoryIndexer.Sdk` 0.17.9 -> 0.17.10 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.22.6

### Changed
- Re-pinned sibling package(s) `IronHive.Abstractions` 0.26.3 -> 0.27.0, `IronHive.Core` 0.26.3 -> 0.27.0, `IronHive.Providers.Anthropic` 0.26.3 -> 0.27.0, `IronHive.Providers.GoogleAI` 0.26.3 -> 0.27.0, `IronHive.Providers.OpenAI` 0.26.3 -> 0.27.0, `IronHive.Providers.OpenAI.Compatible` 0.26.3 -> 0.27.0, `LMSupply.Embedder` 0.65.1 -> 0.66.0, `LMSupply.Generator` 0.65.1 -> 0.66.0, `LMSupply.Reranker` 0.65.1 -> 0.66.0, `TokenMeter` 0.7.4 -> 0.7.5 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.22.5

### Changed
- Re-pinned sibling package(s) `IronHive.Agent` 0.12.3 -> 0.12.4, `IronHive.DeepResearch` 0.12.3 -> 0.12.4 — re-consumption of already-consumed iyulab packages. No source changes.
- Raised `Microsoft.Extensions.*` package references to 10.0.12 (latest servicing release). The re-pinned sibling releases declare `Microsoft.Extensions.*` floors above the previous references.

## 0.22.4

### Changed
- Re-pinned sibling package(s) `Ironbees.Core` 0.14.5 -> 0.14.6, `IronHive.Agent` 0.12.1 -> 0.12.3, `IronHive.DeepResearch` 0.12.1 -> 0.12.3 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.22.3

### Changed
- Re-pinned sibling package(s) `IronHive.Abstractions` 0.26.2 -> 0.26.3, `IronHive.Core` 0.26.2 -> 0.26.3, `IronHive.Providers.Anthropic` 0.26.2 -> 0.26.3, `IronHive.Providers.GoogleAI` 0.26.2 -> 0.26.3, `IronHive.Providers.OpenAI` 0.26.2 -> 0.26.3, `IronHive.Providers.OpenAI.Compatible` 0.26.2 -> 0.26.3 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.22.2

### Changed
- Re-pinned sibling package(s) `IronHive.Agent` 0.12.0 -> 0.12.1, `IronHive.DeepResearch` 0.12.0 -> 0.12.1 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.22.1

### Changed
- Re-pinned sibling package(s) `Ironbees.Core` 0.14.4 -> 0.14.5, `MemoryIndexer` 0.17.8 -> 0.17.9, `MemoryIndexer.Sdk` 0.17.8 -> 0.17.9 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.22.0

### Added
- The permission rules now gate every tool call, and the console approval prompt fires for the
  first time. `ApprovalGatedFunctionInvoker` (IronHive.Agent 0.12.0) sits on top of the resilient
  invoker in the chat client chain: an `Allow` verdict runs the tool, `Deny` returns the reason to the
  model, `Ask` (for example editing `*.json` or `.env*`, or any tool no rule names) shows the
  Spectre.Console approval prompt and runs the tool only on approval. Until now
  `ConsoleApprovalService` was registered and never called, so every `Ask` rule ran unasked.
- `permissions.tools` in `config.yaml`: rules matched by tool name for tools with no dedicated
  category (`WebSearch`, MCP-less plugins, ...). A merge that defines only this section is applied
  like the others.

- `tool_end` events on the server wire. The protocol declared `ToolEndEvent` from the start and
  nothing emitted it: a client saw a tool start and never what it returned. The final chunk's
  consolidated tool outcomes are now relayed as one `tool_end` per call — `success`, `output`, and
  `call_id` matching the `tool_start` — so a client sees a permission-gate refusal
  (`success: false`, `output: "Approval rejected: ..."`) instead of only that the tool started.

- `thinking_delta` events on the server wire: the loop streamed extended-thinking content on its own
  chunk field and the protocol declared the event, but the mapper never connected them, so a client
  with a thinking pane got nothing.
- A test now pins every declared protocol event to a construction site in host source (and every
  request to a consumer), with the still-unemitted ones listed by name and reason — so a declared
  type nothing sends cannot stay silent again.

### Fixed
- The configured `lmsupply.generatorModel` was never read. The LMSupply chat provider was
  registered twice — once on the user's config and once, "for `/model` selection", on a fresh
  `LMSupplyConfig` — and the second registration won, so every local run loaded the class default
  regardless of config or `--model`. Registered once, on the configured models (with `Enabled`
  forced on when LMSupply is not the enabled fallback).
- That class default was `gguf:default`, an alias LMSupply does not register: a fresh install
  failed at its first local inference with "not a registered GGUF alias". The default is now
  `gguf:auto`.
- `--model` no longer loads the configured default model first. The provider initialized the
  default before honouring an override, so a broken default failed an explicit model and a working
  one cost a second model load.

### Changed
- `ConsoleApprovalService` rejects an approval request with a reason when stdin or stdout is
  redirected — `run --server` speaks JSON Lines on those streams, so a prompt must never land in
  them, and a piped one-shot run has nobody to answer. Such a call reaches the model as
  `Approval rejected: ...`; allow the tool by rule if it should run unattended.
- Re-pinned `IronHive.Agent`, `IronHive.DeepResearch` 0.11.1 -> 0.12.0.

## 0.21.2

### Changed
- Re-pinned sibling package(s) `IronHive.Abstractions` 0.26.1 -> 0.26.2, `IronHive.Agent` 0.11.0 -> 0.11.1, `IronHive.Core` 0.26.1 -> 0.26.2, `IronHive.DeepResearch` 0.11.0 -> 0.11.1, `IronHive.Providers.Anthropic` 0.26.1 -> 0.26.2, `IronHive.Providers.GoogleAI` 0.26.1 -> 0.26.2, `IronHive.Providers.OpenAI` 0.26.1 -> 0.26.2, `IronHive.Providers.OpenAI.Compatible` 0.26.1 -> 0.26.2, `LMSupply.Embedder` 0.65.0 -> 0.65.1, `LMSupply.Generator` 0.65.0 -> 0.65.1, `LMSupply.Reranker` 0.65.0 -> 0.65.1 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.21.1

### Changed
- Re-pinned sibling package(s) `Ironbees.Core` 0.14.3 -> 0.14.4, `MemoryIndexer` 0.17.7 -> 0.17.8, `MemoryIndexer.Sdk` 0.17.7 -> 0.17.8 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.21.0

### Added
- `AddendumEvent` (`addendum`) in `IronHive.Host.Protocol`: the text a turn observer appended after a turn now leaves the host as its own event — at most once per turn, after the last `text_delta` and before `turn_end`, only when an observer appended something. Until now it was relayed as one more `text_delta` (the agent carried it as the final chunk's text delta), so a client could not tell the note from the model's words without re-deriving it from the concatenated text. `AgentResponseMapper` maps `AgentResponseChunk.Addendum` (IronHive.Agent 0.11.0) to it.

- `UserMessageRequest.Options` (`TurnOptions`) in `IronHive.Host.Protocol`: a client can narrow or tune one turn — `tool_names` (subset of the agent's registered tools), `tool_mode` (`auto`/`none`/`require_any`/`require:<tool>`), `reasoning_effort`, `temperature`, `max_output_tokens`. The host maps it to the agent loop's per-turn `ChatOptions` override (`TurnOptionsMapper`), field by field: set fields replace the agent's configuration for that turn only, unset fields keep it, nothing persists to the next turn. A tool name that is not registered, or an unknown mode/effort, is answered with an `error` event rather than dropped. A request without `options` serializes exactly as before.
- The CLI's streaming outputs (`--format jsonl` as `{"type":"addendum"}`, and the console paths after the model's text) render a turn observer's note, which IronHive.Agent 0.11.0 no longer delivers as a text delta.

### Changed
- Re-pinned `IronHive.Agent` / `IronHive.DeepResearch` 0.10.5 -> 0.11.0.
- A client that concatenated every `text_delta` into the assistant's answer no longer sees an observer's note in that answer; render `addendum` separately.

## 0.20.15

### Changed
- Re-pinned sibling package(s) `Ironbees.Core` 0.14.2 -> 0.14.3, `IronHive.Abstractions` 0.26.0 -> 0.26.1, `IronHive.Agent` 0.10.4 -> 0.10.5, `IronHive.Core` 0.26.0 -> 0.26.1, `IronHive.DeepResearch` 0.10.4 -> 0.10.5, `IronHive.Providers.Anthropic` 0.26.0 -> 0.26.1, `IronHive.Providers.GoogleAI` 0.26.0 -> 0.26.1, `IronHive.Providers.OpenAI` 0.26.0 -> 0.26.1, `IronHive.Providers.OpenAI.Compatible` 0.26.0 -> 0.26.1, `LMSupply.Embedder` 0.64.0 -> 0.65.0, `LMSupply.Generator` 0.64.0 -> 0.65.0, `LMSupply.Reranker` 0.64.0 -> 0.65.0, `MemoryIndexer` 0.17.6 -> 0.17.7, `MemoryIndexer.Sdk` 0.17.6 -> 0.17.7 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.20.14

### Changed
- Re-pinned sibling package(s) `Ironbees.Core` 0.14.1 -> 0.14.2, `IronHive.Abstractions` 0.25.0 -> 0.26.0, `IronHive.Agent` 0.10.3 -> 0.10.4, `IronHive.Core` 0.25.0 -> 0.26.0, `IronHive.DeepResearch` 0.10.3 -> 0.10.4, `IronHive.Providers.Anthropic` 0.25.0 -> 0.26.0, `IronHive.Providers.GoogleAI` 0.25.0 -> 0.26.0, `IronHive.Providers.OpenAI` 0.25.0 -> 0.26.0, `IronHive.Providers.OpenAI.Compatible` 0.25.0 -> 0.26.0, `LMSupply.Embedder` 0.63.0 -> 0.64.0, `LMSupply.Generator` 0.63.0 -> 0.64.0, `LMSupply.Reranker` 0.63.0 -> 0.64.0, `MemoryIndexer` 0.17.5 -> 0.17.6, `MemoryIndexer.Sdk` 0.17.5 -> 0.17.6 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.20.13

### Changed
- Re-pinned sibling package(s) `Ironbees.Core` 0.13.6 -> 0.14.1, `IronHive.Abstractions` 0.24.1 -> 0.25.0, `IronHive.Agent` 0.10.1 -> 0.10.3, `IronHive.Core` 0.24.1 -> 0.25.0, `IronHive.DeepResearch` 0.10.1 -> 0.10.3, `IronHive.Providers.Anthropic` 0.24.1 -> 0.25.0, `IronHive.Providers.GoogleAI` 0.24.1 -> 0.25.0, `IronHive.Providers.OpenAI` 0.24.1 -> 0.25.0, `IronHive.Providers.OpenAI.Compatible` 0.24.1 -> 0.25.0, `LMSupply.Embedder` 0.62.0 -> 0.63.0, `LMSupply.Generator` 0.62.0 -> 0.63.0, `LMSupply.Reranker` 0.62.0 -> 0.63.0, `MemoryIndexer` 0.17.4 -> 0.17.5, `MemoryIndexer.Sdk` 0.17.4 -> 0.17.5 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.20.12

### Changed
- Re-pinned sibling package(s) `Ironbees.Core` 0.13.5 -> 0.13.6, `IronHive.Agent` 0.10.0 -> 0.10.1, `IronHive.DeepResearch` 0.10.0 -> 0.10.1, `LMSupply.Embedder` 0.61.0 -> 0.62.0, `LMSupply.Generator` 0.61.0 -> 0.62.0, `LMSupply.Reranker` 0.61.0 -> 0.62.0, `MemoryIndexer` 0.17.3 -> 0.17.4, `MemoryIndexer.Sdk` 0.17.3 -> 0.17.4 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.20.11

### Changed
- Re-pinned sibling package(s) `IronHive.Abstractions` 0.24.0 -> 0.24.1, `IronHive.Agent` 0.9.10 -> 0.10.0, `IronHive.Core` 0.24.0 -> 0.24.1, `IronHive.DeepResearch` 0.9.10 -> 0.10.0, `IronHive.Providers.Anthropic` 0.24.0 -> 0.24.1, `IronHive.Providers.GoogleAI` 0.24.0 -> 0.24.1, `IronHive.Providers.OpenAI` 0.24.0 -> 0.24.1, `IronHive.Providers.OpenAI.Compatible` 0.24.0 -> 0.24.1, `LMSupply.Embedder` 0.60.0 -> 0.61.0, `LMSupply.Generator` 0.60.0 -> 0.61.0, `LMSupply.Reranker` 0.60.0 -> 0.61.0, `MemoryIndexer` 0.17.2 -> 0.17.3, `MemoryIndexer.Sdk` 0.17.2 -> 0.17.3, `TokenMeter` 0.7.3 -> 0.7.4 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.20.10

### Changed
- Re-pinned sibling package(s) `Ironbees.Core` 0.13.4 -> 0.13.5, `IronHive.Agent` 0.9.9 -> 0.9.10, `IronHive.DeepResearch` 0.9.9 -> 0.9.10, `LMSupply.Embedder` 0.59.1 -> 0.60.0, `LMSupply.Generator` 0.59.1 -> 0.60.0, `LMSupply.Reranker` 0.59.1 -> 0.60.0 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.20.9

### Changed
- Re-pinned `Ironbees.Core` 0.13.3 -> 0.13.4, `IronHive.Abstractions` 0.22.2 -> 0.24.0, `IronHive.Agent` 0.9.8 -> 0.9.9, `IronHive.Core` 0.22.2 -> 0.24.0, `IronHive.DeepResearch` 0.9.8 -> 0.9.9, `IronHive.Providers.Anthropic` 0.22.2 -> 0.24.0, `IronHive.Providers.GoogleAI` 0.22.2 -> 0.24.0, `IronHive.Providers.OpenAI` 0.22.2 -> 0.24.0, `IronHive.Providers.OpenAI.Compatible` 0.22.2 -> 0.24.0, `LMSupply.Embedder` 0.58.0 -> 0.59.1, `LMSupply.Generator` 0.58.0 -> 0.59.1, `LMSupply.Reranker` 0.58.0 -> 0.59.1, `MemoryIndexer` 0.16.13 -> 0.17.2, `MemoryIndexer.Sdk` 0.16.13 -> 0.17.2.
- GPUStack provider wiring adapted to IronHive 0.23.0/0.24.0: `GpuStackMessageGenerator` was folded into `OpenAICompatibleMessageGenerator`; the host now builds it from `GpuStackConfig.ToOpenAICompatible()` (public since 0.24.0). No behaviour change.

## 0.20.8

### Changed
- Re-pinned sibling package(s) `IronHive.Abstractions` 0.22.1 -> 0.22.2, `IronHive.Agent` 0.9.7 -> 0.9.8, `IronHive.Core` 0.22.1 -> 0.22.2, `IronHive.DeepResearch` 0.9.7 -> 0.9.8, `IronHive.Providers.Anthropic` 0.22.1 -> 0.22.2, `IronHive.Providers.GoogleAI` 0.22.1 -> 0.22.2, `IronHive.Providers.OpenAI` 0.22.1 -> 0.22.2, `IronHive.Providers.OpenAI.Compatible` 0.22.1 -> 0.22.2, `LMSupply.Embedder` 0.57.0 -> 0.58.0, `LMSupply.Generator` 0.57.0 -> 0.58.0, `LMSupply.Reranker` 0.57.0 -> 0.58.0, `MemoryIndexer` 0.16.12 -> 0.16.13, `MemoryIndexer.Sdk` 0.16.12 -> 0.16.13 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.20.7

### Changed
- Re-pinned sibling package(s) `IronHive.Agent` 0.9.6 -> 0.9.7, `IronHive.DeepResearch` 0.9.6 -> 0.9.7, `LMSupply.Embedder` 0.55.4 -> 0.57.0, `LMSupply.Generator` 0.55.4 -> 0.57.0, `LMSupply.Reranker` 0.55.4 -> 0.57.0, `MemoryIndexer` 0.16.11 -> 0.16.12, `MemoryIndexer.Sdk` 0.16.11 -> 0.16.12 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.20.6

### Changed
- Re-pinned sibling package(s) `LMSupply.Embedder` 0.55.0 -> 0.55.4, `LMSupply.Generator` 0.55.0 -> 0.55.4, `LMSupply.Reranker` 0.55.0 -> 0.55.4, `MemoryIndexer` 0.16.8 -> 0.16.11, `MemoryIndexer.Sdk` 0.16.8 -> 0.16.11 — re-consumption of already-consumed iyulab packages. No source changes.

## 0.20.5

### Changed
- GpuStack embedding/rerank provider failures now say what to change: a missing model names the
  `gpustack.embedding_model` / `gpustack.rerank_model` config keys and their `GPUSTACK_*` environment
  variables (and the endpoint/key/model settings when GpuStack is not configured at all), and a
  malformed response names the endpoint path and model that answered. Regression tests pin the
  handles each message must contain.

## 0.20.4

### Fixed
- Re-pinned `LMSupply.Embedder`/`.Reranker`/`.Generator` from `0.54.0` to `0.55.0` — `0.54.0` was
  never actually published to nuget.org for these packages (their published history jumps
  `0.45.0` -> `0.55.0`), so `0.20.3`'s restore failed with NU1603 escalated to error and no nupkg
  for `0.20.3` was ever produced.

## 0.20.3

### Fixed
- The CLI no longer prints an `InvalidOperationException` ("... type only implements
  IAsyncDisposable. Use DisposeAsync to dispose the container.") after every command exits.
  `TypeResolver.Dispose()` was unconditionally calling the DI container's synchronous
  `IDisposable.Dispose()`, which throws whenever any registered service implements only
  `IAsyncDisposable` (e.g. the MCP plugin manager). It now disposes through
  `IAsyncDisposable.DisposeAsync()` when the container supports it, falling back to synchronous
  disposal otherwise.

## 0.20.2

### Changed
- Re-pinned `LMSupply.Embedder`/`.Reranker`/`.Generator` from `0.42.10` to `0.54.0` — patch
  re-consumption of already-consumed sibling packages (a minor gap of 12; cold-GPU-kernel-hang
  protection propagated to all ONNX-backed lm-supply modules). No source changes.

## 0.20.1

### Changed
- Re-pinned `IronHive.Agent`/`.DeepResearch` from `0.9.5` to `0.9.6` — patch re-consumption of
  an already-consumed sibling package, right after `ironhive-agent` 0.9.6 was published. No
  source changes.

## 0.20.0

### Added
- `TurnEndEvent` now carries `InputTokens`/`OutputTokens`/`TotalTokens` (`long?`), summed across
  every model round-trip within the turn. `AgentResponseChunk.Usage` was already being handed to
  `AgentResponseMapper.ToServerEvents` and silently discarded — no new instrumentation needed on
  the agent side. Purely additive (`init`-only properties on an existing record); both server
  transports (`AgentServerRunner`, `AgentHttpRunner`) forward the mapper's own populated
  `TurnEndEvent` and only fall back to a bare one when the turn ends via exception/cancellation
  before the mapper reaches it.

## 0.19.13

### Changed
- Re-pinned `Ironbees.Core` from `0.13.2` to `0.13.3` — patch re-consumption of an already-consumed
  sibling package (lowers the `Microsoft.ML.OnnxRuntime` transitive floor to avoid a known DirectML
  crash). No source changes.

## 0.19.12

### Changed
- Re-pinned `IronHive.Agent`/`.DeepResearch` from `0.9.4` to `0.9.5` — patch re-consumption of
  an already-consumed sibling package. No source changes.

## 0.19.11

### Changed
- Re-pinned already-consumed sibling packages to their latest patch: `Ironbees.Core`
  (`0.13.1`→`0.13.2`), `MemoryIndexer`/`.Sdk` (`0.16.7`→`0.16.8`). No source changes.

## 0.19.10

### Changed
- Re-pinned already-consumed sibling packages to their latest patch/minor: `Cronex.Net`/
  `.Hosting` (`0.4.1`→`0.6.0`), `IronHive.Agent`/`.DeepResearch` (`0.9.1`→`0.9.4`),
  `LMSupply.Embedder`/`.Reranker`/`.Generator` (`0.42.2`→`0.42.10`), `MemoryIndexer`/`.Sdk`
  (`0.16.5`→`0.16.7`), `TokenMeter` (`0.7.0`→`0.7.3`). No source changes.

## 0.19.9

### Documentation
- `README.md` documents the actual response schema for `-o json`/`jsonl` and `sessions
  list`/`delete --output json` for the first time — the "Quick Start" section previously showed
  only invocation examples, never the shape of what came back. Includes the `toolCalls[].success`
  3-state (`true`/`false`/`null`) semantics and the "fields serializing to `null` are omitted, not
  written as `null`" behavior of the shared `JsonSerializerOptions`.

## 0.19.8

### Changed
- Repinned `IronHive.Agent`/`IronHive.DeepResearch` 0.7.2 → 0.9.1 and `IronHive.Abstractions`/
  `.Core`/`.Providers.*` 0.20.0 → 0.22.1 to clear a pin-drift gap that had opened since 2026-08-07.

### Fixed
- `AgentLoopSessionExtensions.SaveTurnAsync` treated `ToolCallResult.Success == null` (outcome
  unknown — no function-invocation middleware in the pipeline) as an error when negating it
  directly. `IronHive.Agent` 0.9.0 made `Success` nullable for exactly this case; the negation now
  only reports an error on an explicit `false`, leaving unknown outcomes unmarked. Regression test:
  `AgentLoopSessionExtensionsTests.SaveTurnAsync_UnknownToolCallOutcome_IsNotReportedAsError`.

## 0.19.7

### Fixed
- `GitHubUpdateServiceTests.UpdateAsync_ReportsProgress` asserted on `IProgress<T>` reports
  immediately after `await`, with no wait for delivery. Without a captured `SynchronizationContext`
  (the case for this test host), `Progress<T>.Report()` dispatches through the ThreadPool and does
  not block the caller, so the callback could still be pending when the assertion ran — observed as
  an intermittent `Collection was empty` CI failure after the xUnit v3/MTP migration. The test now
  gates on the callback actually firing before asserting. Test-only; `GitHubUpdateService` itself
  is unchanged.

### Changed
- Fixed a `dotnet format` whitespace violation in `McpServerE2ETests.cs` (over-indented
  `Dictionary` initializer) flagged by CI's `format` job.

## 0.19.6

### Changed
- Updated `ModelContextProtocol` to 2.2.0 (previously 1.3.0). No public API changes — this
  package has no MCP wiring of its own (only test code exercises basic tool listing/calling via
  `IronHive.Agent`'s MCP plugin manager), so it is unaffected by the capabilities the 2.0
  protocol revision deprecated (roots, sampling, logging).
- Aligned the `Microsoft.Extensions.*` 10.0.9 family to 10.0.11 and the
  `Microsoft.Extensions.AI`/`.AI.Abstractions`/`.AI.OpenAI` trio to 10.9.0 — transitive floors
  raised by the `ModelContextProtocol` update.

## 0.19.5

### Changed
- Bumped `Ironbees.Core` 0.12.1 → 0.13.1, `IronHive.Agent`/`.DeepResearch` 0.7.1 → 0.7.2,
  `IronHive.Abstractions`/`.Core`/`.Providers.*` 0.19.1 → 0.20.0 (dependency freshness, no known
  breaking changes consumed — 860/860 tests unchanged).

## 0.19.4

### Documentation
- CHARTER.md/README.md never stated that `IronHive.Host` is built on top of the separate
  `IronHive.Agent` package (PackageReference; the agent loop, context/compaction, mode system,
  MCP plugins, and permission engine live there) — CHARTER.md's own responsibility line even
  described host as owning the runtime "그 자체", and README's Philosophy section/feature list
  implied host owns the agent loop directly. An external consumer evaluating `ironhive-host` vs
  `ironhive-agent` for an integration point had no documented way to tell they aren't competing
  implementations. Both docs now name the dependency explicitly; no code changed.

## 0.19.3

### Changed
- Bumped `Ironbees.Core` 0.10.0 → 0.12.1, `IronHive.*` 0.14.0 → 0.19.1, `IronHive.Agent`/
  `.DeepResearch` 0.5.0 → 0.7.1, `LMSupply.*` 0.37.1 → 0.42.2, `MemoryIndexer`/`.Sdk` 0.16.1 →
  0.16.5, `TokenMeter` 0.6.2 → 0.7.0 (dependency freshness, no known breaking changes consumed —
  full test suite unchanged at 860/860, one flaky wall-clock benchmark test observed under
  concurrent-build load and confirmed passing in isolation).

## 0.19.2

### Changed — MCP plugin health checks now run on Cronex's hosted scheduler

`McpHealthCheckService` used to build its own `CronexScheduler` and drive it directly. It now wires
the same periodic health check through `Cronex.Net.Hosting`'s `ICronexHandler`/`CronexBackgroundService`,
so the scheduling and background-execution logic is exercised through the shared library surface
instead of being reimplemented locally. `Start()` is now `StartAsync(CancellationToken)` — the one
caller in `RunCommand` has been updated; no other observable behavior changes (same expression,
same event, same disposal semantics).

## 0.19.1

### Fixed — resumed sessions lost their tool-call history

`SessionManager.RestoreContextAsync` silently dropped tool-use and tool-result transcript entries
when rebuilding a session's context, so a resumed session lost every tool call it had ever made
with no trace it happened. Both entry kinds are now mapped onto the same
`FunctionCallContent`/`FunctionResultContent` types the rest of the `Microsoft.Extensions.AI`
surface already uses, so tool history survives a restore like the rest of the transcript does.

## 0.19.0

### Changed — the browser runtime leaves the dependency graph

`IronHive.Agent` and `IronHive.DeepResearch` move to 0.5.0, which take WebFlux 0.7.0. WebFlux no
longer carries `Microsoft.Playwright`; dynamic rendering now lives in a separate `WebFlux.Playwright`
package that only consumers who crawl JavaScript-rendered pages install.

Host is where the DeepResearch reference lives, so without this hop the payload reached every Host
consumer regardless of what the layers below it did. A clean rebuild with the previous pins produced
a `.playwright` directory, a Playwright assembly and a bundled node runtime; with these it produces
none of them. In a self-contained single-RID publish the same reference had been observed pulling in
platform-specific node runtimes for platforms that were not the publish target.

Host does not use dynamic rendering, so `WebFlux.Playwright` is deliberately not referenced. A
consumer that needs it adds the package directly; the namespace and registration call are unchanged.

The `IronHive.Abstractions`/`IronHive.Core` pins are unchanged at 0.14.0. That drift predates this
release and spans a breaking version, so advancing it is a separate decision.

## 0.18.0

Dependency realignment: host had been pinned to `IronHive.* 0.8.2` while the core
moved to 0.14.0 (six minors), with the rest of the iyulab set drifting alongside it. This lifts the
whole set and drops the NU1903 suppression that the stale pins had made necessary.

### Changed (breaking, 0.x)
- **OpenAI-compatible providers moved to `IronHive.Providers.OpenAI.Compatible`.** IronHive 0.14.0
  removed `OpenAIConfig.Api`/`OpenAIApiSurface`, making the provider-isolation split explicit:
  GPUStack now uses `GpuStackConfig` + `GpuStackMessageGenerator`, and xAI / LM Studio use
  `OpenAICompatibleConfig` + `OpenAICompatibleMessageGenerator`. Model listing still goes through
  `OpenAIModelFinder`, built from each config's `ToOpenAI()` view — the wiring upstream's own
  `AddGpuStackProviders` uses. Behavior is preserved; only the types behind the registration changed.
- **`ITextCompletionService` for memory services is now `MemoryIndexer.Interfaces.ITextCompletionService`.**
  MemoryIndexer 0.16.0 dropped its `Flux.Abstractions` edge and owns the contract itself, so host no
  longer pulls flux transitively.

### Fixed
- **NU1903 suppression removed.** The `NoWarn` entry hid transitive high-severity advisories rather
  than being inert; with the pins current, no vulnerable transitive remains and a future one will fail
  the build instead of being silently absorbed. `NU1902` (OpenTelemetry/MessagePack, no fix published)
  and `NU5104` (MCP prerelease) keep their suppressions — those premises still hold.

### Dependencies
- `IronHive.*` 0.8.2 → **0.14.0** · `IronHive.Agent`/`.DeepResearch` 0.2.18 → **0.4.0** ·
  `Ironbees.Core` 0.6.4 → **0.10.0** · `LMSupply.*` 0.34.17 → **0.37.1** ·
  `MemoryIndexer(.Sdk)` 0.15.2 → **0.16.1** · `TokenMeter` 0.4.0 → **0.6.2** ·
  `ToolCallParser` 0.2.1 → **0.4.0** · `OpenAI` 2.11.0 → **2.12.0**.
- Added `IronHive.Providers.OpenAI.Compatible`.

## 0.17.0

Dedupe host's forked copies of three `IronHive.Agent` clusters (SubAgent, Tools, Ironbees) that had silently diverged since the 0.16.0 rename — host now consumes the canonical `IronHive.Agent` types directly.

### Fixed
- Ironbees multi-agent orchestration (`AddIronbeesOrchestration`) previously executed **zero tools** — host's forked `ChatClientFrameworkAdapter` had no tool-execution loop at all. It now uses `IronHive.Agent.Ironbees.ChatClientFrameworkAdapter`, which supports up to `MaxToolTurns` (default 20) tool-call iterations, permission checks, and dynamic tool/MCP provisioning via `IronbeesOptions.EnableToolExecution` + `WorkingDirectory`.
- The `"orchestrated"` keyed `IAgentLoop` (`AddIronbeesOrchestration`) previously never wired `IConversationStore` into `OrchestratedAgentLoop`, so `IronbeesOptions.ConversationsDirectory` was silently ignored and history/clear were permanent no-ops. Conversation persistence now works end-to-end on this path. `IronbeesOptions.DefaultAgentName` is now honored on this path as well (previously ignored).

### Removed (BREAKING)
- Removed the unused sub-agent-spawning feature: `IronHive.Host.Agent.SubAgent.*` (`ISubAgentService`, `SubAgentContext`, `SubAgentResult`, `SubAgentService`, `SubAgentType`), `IronHive.Host.Tools.SubAgentTool`, and config types `SubAgentConfig`/`ExploreAgentConfig`/`GeneralAgentConfig`. None of this was reachable from any host entry point (CLI/server/embed) — the production tool-list builder (`AgentLoopFactory`) never used the `ISubAgentService`-accepting `BuiltInTools.GetAll` overloads.
- Removed the `subAgent` top-level `config.yaml` key (`IronHiveConfig.SubAgent`) as a consequence — it configured the now-removed feature. Existing `subAgent.*` entries in `config.yaml` are ignored with a logged warning (unknown-key handling introduced in 0.15.0), not an error.
- Removed duplicate `IronHive.Host.Tools.TodoTool` (byte-identical to `IronHive.Agent.Tools.TodoTool`) in favor of the canonical type.
- Removed duplicate `IronHive.Host.Ironbees.*` (`ChatClientFrameworkAdapter`, `OrchestratedAgentLoop`, `IronbeesServiceCollectionExtensions`) in favor of `IronHive.Agent.Ironbees.*`.

## 0.16.0

- BREAKING: SDK package renamed `IronHive.Host.Core` -> `IronHive.Host`; namespaces `IronHive.Host.Core.*` -> `IronHive.Host.*`.
- BREAKING: CLI tool package renamed `IronHive.Host` -> `IronHive.Cli` (tool command `ironhive` unchanged). Old `IronHive.Host` tool package is deprecated; install via `dotnet tool install -g IronHive.Cli`.
- Releases now self-hosted on `iyulab/ironhive-host`; `ironhive-cli-releases` archived (existing v0.11-0.15 download URLs preserved).

## [0.15.0]

### Changed (BREAKING)
- Host configuration now loads from `~/.ironhive/config.yaml` and `./.ironhive/config.yaml` (YAML, 4-scope merge: global < project < .env < environment), matching the long-documented behavior. Previously the runtime only read `~/.ironhive/settings.json` (JSON) and silently ignored config.yaml.
- A legacy `~/.ironhive/settings.json` is automatically migrated to `config.yaml` on first run.
- `ironhive get`/`set`/`unset` now read and write `config.yaml` (previously settings.json).
- Acronym config sections use lowercase YAML keys (`openai`, `googleai`, `azureopenai`, `lmsupply`, `lmstudio`); unknown top-level keys now log a warning instead of being silently dropped.

### Removed (BREAKING)
- Removed unused public types from `IronHive.Host.Core`: `MergedConfig`, `ContextConfig`, `SessionConfig`, `ClaudeMdConfig`, and `SettingsManager`. These had no runtime consumers; external consumers referencing them must migrate to `ConfigurationManager` / `IronHiveConfig`.
- Removed the config-layer CLAUDE.md aggregation (`LoadClaudeMd`/`GetMergedClaudeMdContent`) — it was never wired into the live path.
