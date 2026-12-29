# Builder Queue — Archive

> Shipped rows and historical narrative moved out of [`BUILDER_QUEUE.md`](../../docs/BUILDER_QUEUE.md) on 2026-09-06.
> **Nothing here was edited.** Each row's prose is the text that was in its Item cell, re-homed from a
> table cell into ordinary markdown; only whitespace changed. Status cells were normalized to the
> four-mark vocabulary and nothing else was.
>
> This file is an archive, not a queue. Nothing in it is claimable.
>
> ⚠ **Two kinds of reference below no longer resolve where they say.** The prose cites
> `§ Dependency / ordering notes`, `§ Cross-repo handoffs` and `§ Documented fast-follows`
> as if they were in the same file; they moved in the same commit to
> [`queue/ORDERING-NOTES.md`](../../docs/queue/ORDERING-NOTES.md),
> [`queue/CROSS-REPO-HANDOFFS.md`](../../docs/queue/CROSS-REPO-HANDOFFS.md) and
> [`queue/FAST-FOLLOWS.md`](../../docs/queue/FAST-FOLLOWS.md). And *above* / *below* / *this file* were
> written when every row shared one document. Both were left verbatim rather than reworded,
> which would be a content edit.

---

## Shipped rows (148)

### GV-1 — GV Messages PR1 — Foundation + IA shell.

| Field | Value |
|---|---|
| Status | ✅ |
| Plan | [`plans/.../pr1-foundation-ia-shell.md`](../superpowers/plans/2026-06-20-gv-messages-pr1-foundation-ia-shell.md) |
| Spec / handoff | [handoff](../design-handoffs/HANDOFF-phone-messages-voicemail-sms.md) · [ADR-022](../../docs/decisions/2026-06-20-gvbridge-voicemail-sms-integration.md) |
| Depends on | — |
| Branch | `feat/gv-messages-pr1-foundation` |

**GV Messages PR1 — Foundation + IA shell.** DTOs + `GvBridgeApiService` voicemail/SMS read methods (delete stale "no SMS routes" comment) + absolute audio-URL builder; `PhoneHubService` `GvSmsReceived`/`GvVoicemailReceived`; `GvBridgeStatusService` (~10s poll); `RotaryPhoneAuthHandler` seam (OFF); `PhoneUnreadState`; config keys + DI; restructure `PhonePage` into the unified Messages feed (segmented filter + "More ▸" rail + missed-call badge, calls folded in).

---

### GV-2 — GV Messages PR2 — Voicemail surface.

| Field | Value |
|---|---|
| Status | ✅ |
| Plan | [`plans/.../pr2-voicemail-surface.md`](../superpowers/plans/2026-06-20-gv-messages-pr2-voicemail-surface.md) |
| Spec / handoff | [handoff Screen A/B](../design-handoffs/HANDOFF-phone-messages-voicemail-sms.md) · [ADR-022 D4/D5/D6](../../docs/decisions/2026-06-20-gvbridge-voicemail-sms-integration.md) |
| Depends on | GV-1 |
| Branch | `feat/gv-messages-pr2-voicemail` |

**GV Messages PR2 — Voicemail surface.** Voicemail rows (all list states) + inline accordion `VoicemailPlayer` (seekable Range scrubber, buffering/playing/paused/ended/audio-error incl. 502, transcript present/pending/absent) + `GvVoicemailReceived` new-arrival (never steal screen / never pause audio) + reconnecting-banner gate + UI-local mark-heard with flagged no-op `MarkVoicemailReadAsync` seam (decision 4).

---

### GV-3 — GV Messages PR3 — Texts surface.

| Field | Value |
|---|---|
| Status | ✅ |
| Plan | [`plans/.../pr3-texts-surface.md`](../superpowers/plans/2026-06-20-gv-messages-pr3-texts-surface.md) |
| Spec / handoff | [handoff Screen C/D](../design-handoffs/HANDOFF-phone-messages-voicemail-sms.md) · [ADR-022 D5/D7/§8](../../docs/decisions/2026-06-20-gvbridge-voicemail-sms-integration.md) |
| Depends on | GV-1 |
| Branch | `feat/gv-messages-pr3-texts` |

**GV Messages PR3 — Texts surface.** Thread-list rows (all states) + master-detail conversation (inbound/outbound bubbles, append-in-place on inbound when open — no toast) + `GvSmsReceived` + compose/reply + new-recipient composer + on-screen `TouchKeyboard` **all feature-flagged OFF** via `GvBridgeSendService` (`SendNotAvailableException` until `RotaryPhone:Gv:SendEnabled` + endpoint ship) with optimistic/sending/sent/failed-preserve-text + 429/in-flight/degraded guardrails. Includes the "open a thread back to RotaryPhone" deliverable (GV mark-read, audio-endpoint auth posture, send-shape confirmation).

---

### GV-4 — Wire GV mark-read / durable read-state.

| Field | Value |
|---|---|
| Status | ✅ [#441](https://github.com/mmackelprang/RTest/pull/441) |
| Plan | [`plans/.../pr4-mark-read.md`](../superpowers/plans/2026-06-20-gv-messages-pr4-mark-read.md) |
| Spec / handoff | [ADR-024](../../docs/decisions/2026-06-20-gv-mark-read-durable-readstate.md) · [ratification reply](file:///D:/prj/RotaryPhone/docs/handoffs/radioconsole-gv-markread-reply.md) (`D:/prj/RotaryPhone/docs/handoffs/radioconsole-gv-markread-reply.md`) |
| Depends on | **GV-2** (`MarkVoicemailReadAsync` seam) + **GV-3** (SMS read surface). _Shipped flag-OFF (`MarkReadEnabled=false`) — **no network calls, no new affordances, no visual change** on merge. One intended behavior delta while off: the optimistic read flip is no longer replayed onto refetched lists, so pressing **Refresh** after hearing a voicemail restores the unread marker (ADR-024 §2 by design; resolves when both flags are on). **RotaryPhone is no longer owner-HELD**: their `MarkRead` / thread-read routes + `ReadStateChanged` broadcast are shipped and dark by config only (`GVBridge:EnableMarkRead=false`). Lighting up is a **two-side config flip**, not a build wait._ |
| Branch | `feat/gv-messages-pr4-mark-read` |

**Wire GV mark-read / durable read-state.** Fast-follow that flips read-state from UI-local to **durable via GV write-through** (Google is single source of truth; NO local store): repoint the GV-2 `MarkVoicemailReadAsync` seam at `POST /api/gvbridge/voicemail/{id}/read`, add the SMS-thread sibling (`POST /api/gvbridge/sms/threads/{threadId}/read`), subscribe to the unified `ReadStateChanged` SignalR event on the existing `/hub`, reconcile **idempotently keyed by `(id-or-threadId + isRead)`** (RotaryPhone echoes unconditionally, incl. to the originator), drop UI-local seeding (list endpoints' `isRead`/`hasUnread` are source-of-truth on reload), behind `RotaryPhone:Gv:MarkReadEnabled` (default off). No unread toggle (hidden). No new auth.

---

### GV-8 — Distinguish a failed conversation load from an empty one (the silently-empty texts pane).

| Field | Value |
|---|---|
| Status | ✅ [#461](https://github.com/mmackelprang/RTest/pull/461) |
| Plan | [`plans/.../gv-texts-load-error-state.md`](../superpowers/plans/2026-07-31-gv-texts-load-error-state.md) |
| Spec / handoff | [UAT F-1/F-2](../uat/2026-07-31-gv-live-data/REPORT.md) · [root-cause § Defect C](../uat/2026-07-31-gv-live-data/F-1-DIAGNOSIS.md) · [handoff error-state copy](../design-handoffs/HANDOFF-phone-dark-theme-and-scrollbars.md) · [**GV-8 UAT — 10/10, 0 HIGH/MEDIUM**](../uat/2026-07-31-gv8-error-state/REPORT.md) |
| Depends on | **GV-3** (texts surface: `PhoneTextsPanel`, `PhoneMessagesPanel`, `PhonePage` thread-open path). _**SHIPPED 2026-07-31.** Verified against a **genuine upstream HTTP 502** during a natural auth blackout (`psidtsAgeSeconds` 707), not a synthesised failure: the pane rendered `cloud_off` + "Couldn't load messages." + a working `Retry`. C7 confirmed the opposite failure mode is **not** introduced — a genuinely empty group thread still reads as **empty**. **One user-visible behavioural delta, by design (Task 6): a failed thread open no longer marks the thread read** — the unread dot is restored rather than silently cleared for a conversation the user was never shown, and the durable write-through is skipped (which also avoids 2-3 more upstream Google calls inside a dead auth window). A **successful `Retry` then performs the read-marking the failed open skipped**, so the dot does not linger once the conversation actually renders. A *successful* load followed by a *failed* mark-read still keeps the optimistic flip and reconciles later — ADR-024 §2, deliberately unchanged. Pre-merge review found 0 HIGH / 3 MEDIUM and a Polisher pass 1 HIGH / 1 MEDIUM / 1 LOW; all seven fixed. Two LOW deferred with justification (skeleton shimmer amplitude — a design-token question spanning every skeleton in the app; and a deploy-script runtime default), triaged 2026-07-31 into **UX-1** (shimmer amplitude — new row) and **OPS-1 (c)** (the deploy runtime default — folded, not standalone); a third item Builder flagged forward, the missing thread-list `== null` guard, is folded into **GV-9**. **⚠ ONE THING IN THIS PR IS SHIPPED BUT NOT LIVE-VERIFIED — `M-1`. Do not record it as proven.** Polisher's M-1 fix is the `Error && Messages == null` ordering (`PhoneTextsPanel.razor:61`) — *arriving content outranks a stale error flag*, so an inbound SMS landing on an open-but-failed thread renders the message rather than staying on `cloud_off`. It is **unit-covered** (`PhoneTextsPanelTests:141` — `Conversation_ShowsMessages_WhenErrorSetButMessagesArrived`) but was **never observed live**: it needs a **real inbound SMS to land while a failed thread is open**, no inbound traffic arrived during the UAT window, and the Tester **correctly declined to inject a synthetic message** rather than manufacture a pass. What *is* established live is the branch ordering around it (skeleton → error → empty → list, all four observed). **It is cheap to close opportunistically and needs no cycle:** text the GV number during a blackout (`psidtsAgeSeconds` 660–1200) with the failed thread open, and watch the pane. Also tracked in § Dependency / ordering notes. **Explicitly NOT blocked on RotaryPhone.** Their two defects (§ Cross-repo handoffs #5/#6) make this failure **rare**; this row makes it **honest**. Neither subsumes the other — shipping only theirs would leave a surface whose only defence is that the backend seldom fails. **Same bug class as GV-6** (every non-2xx → `null`) and deliberately kept separate; the reasoning is in § Dependency / ordering notes._ |
| Branch | `fix/gv-texts-load-error-state` |

**Distinguish a failed conversation load from an empty one (the silently-empty texts pane).** UAT **F-1** (HIGH): opening a text thread renders **"Start the conversation below."** with **no error, no spinner, no retry** — a 502 and a genuinely empty thread are indistinguishable on screen, and the failure is invisible to browser instrumentation (0 console errors, 0 failed requests — the page is Blazor Server, so the fetch happens server-side over SignalR).

**Root-caused, confirmed by source:** `GvBridgeApiService.GetSmsThreadMessagesAsync` (`src/Radio.Web/Services/ApiClients/GvBridgeApiService.cs:204-218`) wraps `GetFromJsonAsync` in `catch (Exception) { log; return null; }`, and `GetFromJsonAsync` calls `EnsureSuccessStatusCode()`, so **every non-2xx, timeout and deserialization error collapses to `null`** with no status distinction; then `PhonePage.razor:632` does `_openThreadMessages = messages?.Messages.ToList() ?? new()`, after which the two states are **byte-identical**. No `_openThreadError` field exists.

**Scope:** (a) make the API client express *outcomes* (result type / status) instead of a bare `null`; (b) add `_openThreadError` / `_openThreadLoading` page state and pass `Loading` + `Error` through `PhoneMessagesPanel.razor:184-191`, which today passes **neither** although **both parameters already exist** on `PhoneTextsPanel` (`PhoneTextsPanel.razor:172-173`) — this is also why the UAT saw **no spinner**: the skeleton branch is unreachable dead code in this hosting; (c) add the missing **error branch** to `PhoneTextsPanel.razor:36-68` (today exactly three branches — skeleton / empty / list, **no error branch at all**), reusing the **F-6** pattern verbatim from `PhoneMessagesPanel.razor:110-117` — `cloud_off` + **"Couldn't load messages."** + `Retry` — a string already specified at [`HANDOFF-phone-dark-theme-and-scrollbars.md:310`](../design-handoffs/HANDOFF-phone-dark-theme-and-scrollbars.md); (d) fold in UAT **F-2** (MEDIUM) — the "Start the conversation below." copy must appear **only** for a genuine empty. Today it fires on failure *and* invites a reply into a hard-disabled composer (`SendEnabled=false`), which on a short-code thread is doubly wrong.

**The fix template already exists one level up:** the thread list does this correctly — `PhonePage.razor:595-616` sets `_threadsError` (and toasts "Showing the last update" when a cached list exists) and `PhoneMessagesPanel.razor:110-117` renders `cloud_off` + `Retry` off that flag.

**This is mostly copying an already-designed pattern down one level.** **Test gap is explicit:** `tests/Radio.Web.Tests/Services/GvBridgeApiServiceVoicemailSmsTests.cs:81` asserts **only** the happy path — add a non-2xx case there **plus** a bUnit case asserting the pane renders the **error** state, not the empty state.

**Do NOT attempt a client-side escaping workaround for the group-thread `%2F` bug** (that is RotaryPhone's — § Cross-repo handoffs #5): both double-escaping (`%252F`) and a raw `/` were tested and both fail, the latter falling through to their SPA fallback and returning `index.html` with HTTP 200.

---

### OPS-1 — Build stamp on `radio-web` + deploy verification for both services.

| Field | Value |
|---|---|
| Status | ✅ [#485](https://github.com/mmackelprang/RTest/pull/485) |
| Plan | _plan TBD (small; scope is fully specified in this row)_ |
| Spec / handoff | [ADR-024 §3.3 amendment](../../docs/decisions/2026-06-20-gv-mark-read-durable-readstate.md) (context: the incident that surfaced it) · [GV-8 UAT `L-2`](../uat/2026-07-31-gv8-error-state/REPORT.md) |
| Depends on | — |
| Branch | `feat/ops-web-build-stamp` |

**Build stamp on `radio-web` + deploy verification for both services.** **Most of this already exists — scope is the gap, not a greenfield build.** `Directory.Build.props` already stamps the git SHA into `AssemblyInformationalVersion` (`_StampGitCommitHash`), `Deploy-ToLinux.ps1` already passes `-p:SourceRevisionId` to **both** publishes and already **fails loudly (`exit 1`) on an API SHA mismatch**, and `Radio.API` already serves `GET /api/health/version` → `VersionInfoDto { GitSha, GitShaShort, InformationalVersion, AssemblyVersion, BuildTimestampUtc, AssemblyName }`.

**Two gaps remain, and together they are exactly the 2026-07-30 incident:** (1) **`Radio.Web` exposes no version endpoint at all** — its assembly already carries the correct SHA, it is simply unreadable at runtime; (2) **deploy verifies `radio-api` only** — for `radio-web` it checks `systemctl is-active` and nothing more, so a stale web binary passes verification silently. Add a minimal-API `GET /api/health/version` to `Radio.Web` (matching the existing `app.MapGet("/api/albumart/…")` convention — Radio.Web has no Controllers dir), returning the same shape; extend the deploy verify block to poll `:5002` and fail identically on mismatch. Also document that `BuildTimestampUtc` is file-mtime, i.e. *landed-on-disk* time, not compile time — the SHA is the authoritative signal.

**Interim stopgap, proven in the GV-8 UAT — reference it in the plan and keep it documented until the endpoint ships:** grep the deployed web binary for a symbol that exists only on the branch under test — `grep -ac RetryOpenThreadAsync /opt/radio-console/web/Radio.Web` (non-zero → the new binary is live). The Tester used `OpenThreadLoading`, `RetryOpenThreadAsync` and `GvCallOutcome` to confirm freshness by hand, precisely because `systemctl is-active` had reported a healthy service while proving nothing about *which* binary was running. Now also recorded in `CLAUDE.md` § Deployment.

**(c) FOLDED IN 2026-07-31 — the script's runtime default does not match the box (GV-8 UAT `L-2`, LOW, but sharp).** `deploy/Deploy-ToLinux.ps1:51` declares `[ValidateSet("linux-arm64","linux-x64")] [string]$Runtime = "linux-arm64"`, while `uname -m` on `192.168.86.50` is **`x86_64`** — so the **literal documented invocation** `Deploy-ToLinux.ps1 -TargetHost 192.168.86.50` publishes and ships **ARM64 binaries to an x64 host**. This nearly cost the GV-8 UAT its validity; the correct call is `-Runtime linux-x64` and the report records it as the rollback recipe.

**Fix direction, not prescribed:** probe `uname -m` over the SSH session the script already opens and **fail before publishing** on mismatch (cheapest, and it cannot go stale), and/or derive the default from the target host instead of hardcoding one.

**Note the sibling default has the identical shape** — `$TargetHost` defaults to **`piradio`**, which does not resolve from WSL (§ Dependency / ordering notes) — so the real defect is *"the script's defaults describe a box that no longer exists,"* and a `uname -m` guard fixes the half that silently produces a wrong-architecture deploy rather than an obvious connection failure.

**Why this is folded here rather than standing alone:** it is the **same file** and the **same failure class** as gap (2) above — *the deploy reports success without proving what it did* — so one Builder cycle should own deploy integrity end to end; a separate row would put two PRs on one script for a ~5-line change. _Splittable back out if OPS-1 slips: it has no dependency on the version endpoint and could ship on its own in an afternoon._

---

### KIOSK-1 — One kiosk launch line, and it works under Wayland.

| Field | Value |
|---|---|
| Status | ✅ |
| Plan | [`plans/.../kiosk-desktop-launcher.md` § Part A](../superpowers/plans/2026-08-18-kiosk-desktop-launcher.md) |
| Spec / handoff | [handoff](../design-handoffs/HANDOFF-kiosk-desktop-launcher.md) |
| Depends on | [#479](https://github.com/mmackelprang/RTest/pull/479) |
| Branch | `fix/kiosk-launch-contract` |

**One kiosk launch line, and it works under Wayland.** **This row exists because every deploy currently leaves the screen dead, and the script itself documents why.** `Deploy-ToLinux.ps1:376` relaunches the kiosk with `DISPLAY=:0 nohup google-chrome …` on a box that runs **Wayland**, which its own comment at `:369-374` labels a *"KNOWN DEFECT, deliberately not fixed here."* The owner hit it live on 2026-08-18.

**The replacement is verified by hand, not proposed:** `systemd-run --user --collect google-chrome --kiosk … --ozone-platform=wayland …`, which starts the browser from the graphical session's *own* service manager and therefore inherits that session's `WAYLAND_DISPLAY` / `DBUS_SESSION_BUS_ADDRESS` instead of an SSH shell's.

**Confirmed by 2 established connections to `:5002` afterwards — and that is the meaningful check, not process existence: during the 2026-08-02 outage Chrome was running and `radio-web` returned 200 for ~33 hours while the count was 0.** Scope: a new `deploy/debian-x64/kiosk/bin/radio-kiosk-launch` that becomes the **single definition** of the kiosk command line (three callers converge on it — autostart, deploy, and the desktop icon — which today carry three different flag sets); a dedicated `--user-data-dir=~/.config/radio-kiosk-chrome`, which **pays for itself three times**: it lets `KIOSK-2`'s Exit spare the GV bridge, it **restores CDP on `:9223`** (Chrome ≥136 silently ignores `--remote-debugging-port` on the default profile), and it makes `--password-store=basic` safe **by construction** on a profile that was `basic` from first run — `CLAUDE.md` measured that flag destroying 45 `v11` → 16 `v10` cookies on an existing profile; **`setup-kiosk.sh` fixed to `install -m 755`, NOT `chmod +x`** (with the default umask `+x` yields **775**, and GNOME silently refuses to launch a group-writable `.desktop` — that mode bit is the entire reason the box's `GV-Bridge.desktop` was unlaunchable); the **missing repo→`~/Desktop` installer**, which is the root cause of the whole drift problem (the in-tree `radio-console.desktop` has carried `--password-store=basic` since Aug 11 and the live copy still does not, because nothing has ever installed it — **three separate instances of this drift turned up in one day**); and dropping **`onboard`** from `deploy/provision/packages.sh:88` + the autostart entry, which `docs/uat/2026-08-03-osk-wayland-viability/REPORT.md` already recommended (Chrome 151 on Wayland issues **zero** `zwp_text_input_v3.enable()` calls, so the OS keyboard cannot type into the kiosk at all).

**⚠ Two `Deploy-ToLinux.ps1` details that will silently misfire if skipped:** the stop block's cache and `Singleton*` paths point at `~/.cache/google-chrome` and `~/.config/google-chrome`, which belong to the **default** profile — a `--user-data-dir` profile keeps both **inside itself**, so leaving them alone clears the wrong cache and leaves the kiosk's own lock in place; and its comment at `:146-154` describes exactly those paths, so it becomes a **false comment** unless rewritten with the diff (this repo's `## Pre-Merge Review` rule).

**⚠ Merge-order: `KIOSK-1` BEFORE `KIOSK-2`, and it is not a preference** — every piece of `KIOSK-2` (scoped exit, single-instance guard, launcher) needs the dedicated profile to already exist; landing `KIOSK-2` first would mean matching the kiosk on the *absence* of a flag, which the design explicitly rejects as fragile. Plan Tasks **A0–A7**; A0 is a **box-probe task that pins four unknowns** (zenity's GTK major, `--timeout`/`--icon-name`/`--default-cancel` support, whether `WAYLAND_DISPLAY` is in `systemctl --user show-environment`, the `rotary-phone` unit name) and **must run first** — several later choices branch on its output.

**⚠ PROMOTED above `TEST-1` on 2026-08-18 with the owner's explicit approval, and the reason is the blast radius rather than the size of the fix: this defect fires on **every single deploy** and costs a dead kiosk screen each time, so it taxes every other row in this queue — including `TEST-1`'s own verification, which needs a live panel to confirm anything on the box. `TEST-1` remains the highest-priority row of the 2026-08-10 tranche; this is one row jumping it, not a re-ordering of that tranche.**

---

### TEST-1 — Stop the suite producing false CI signals — four flaky tests, and the ambient-`localhost:5000` defect underneath them.

| Field | Value |
|---|---|
| Status | ✅ [#483](https://github.com/mmackelprang/RTest/pull/483) |
| Plan | _(a) done — and widened from 1 test to 3: `Fall` and `Ring` had the identical click-then-assert shape and raced the same await; only `Phase` had lost. (b) measured and **re-filed as `TEST-3`** — not this defect. (c) done: transport seam on all four hub services + an `IHttpMessageHandlerBuilderFilter` covering every `AddHttpClient<T>()`. **Verified with a listener bound to the port during full runs: 74 connections → 0 on :5000, 0 on :5004**, 877/877 Web and 325/325 API. UAT on the live app: all four hub services connected in production config with events flowing. Pre-merge review caught a comment of mine that overclaimed safety — `GetCoverArtUrlAsync` builds its own `HttpClient`, so the stub covered one of two transports; fixed with a second seam plus a regression test proven able to fail._ |
| Spec / handoff | _no spec doc — the diagnosis is in this row_ · provenance: the 2026-08-10 "no audio from the soundbar" debugging session (PRs #467 / #468 / #469) |
| Depends on | — _(no code dependency; claimable now, and **should be claimed before the other seven** — every one of them is verified by this suite)_ |
| Branch | `fix/test-rig-hermetic-and-flaky-waits` |

**Stop the suite producing false CI signals — four flaky tests, and the ambient-`localhost:5000` defect underneath them.**

**Highest priority of the 2026-08-10 tranche.** Four distinct tests failed under timing/load pressure on 2026-08-10 and passed on retry, during a debugging session that was chasing a real audio bug — **the flake was read as a regression and produced a wrong diagnosis before it was recognised as noise.** That is the cost this row exists to remove: a suite that lies intermittently makes every other row's verification untrustworthy.

**Three parts, and (c) is the actual fix.** **(a) A bUnit assertion raced across a real `await`.** `ModePicker_ClickingPhase_ActivatesPhaseSegment` (`tests/Radio.Web.Tests/Components/Shared/VisualizerPanelTests.cs:184-193`) clicks the Phase segment and asserts `is-active` / `aria-selected` **immediately**, with no wait for the re-render. `phase.Click()` dispatches `VisualizerPanel.SelectMode` (`src/Radio.Web/Components/Shared/VisualizerPanel.razor:207-229`), which assigns `_currentMode` **only after** `await UnsubscribeFromCurrentMode()` — and that await **completes synchronously when the SignalR hub is disconnected but makes a real network round-trip when it is connected**, which is exactly why this passes locally and flakes on the runner. Fix: wrap the assertions in `cut.WaitForAssertion(...)`.

**⚠ This is NOT loosening the assertion — it is the same condition, waited for rather than raced.** Do not re-file it as "the test was made permissive."

**Five files in this project already use the idiom — copy one rather than inventing a wait:** `Components/Pages/PhonePageThreadLoadErrorTests.cs`, `Components/Pages/PlayHistoryPageTests.cs`, `Components/Shared/CastDeviceDropdownTests.cs`, `Components/Shared/RadioControlPanelTests.cs`, `Components/Shared/PhoneStatusHeroTests.cs`.

**(b) ⚠ MEASURED AND RE-FILED 2026-09-01 — this part was misdiagnosed and is NOT part of this row.** The record described three `Radio.API.Tests` timing out at 30–46 s. Measured: **16–18 tests inflate and none times out** (325 passed / 0 failed both under load and alone), worst case **14.2 s**. Every inflated test is the **first-executed test of a class holding `IClassFixture<CustomWebApplicationFactory<Program>>`** — 17 such classes, 17 entries — so what is measured is host boot, which xUnit bills to the collection's first test.

**`Radio.API.Tests` cannot reach the network at all**: every `HttpClient` comes from `_factory.CreateClient()` over an in-memory `TestServer`. Control run of the project alone against 40 CPU-burner processes with `:5000` closed reproduced it exactly (1.05 s → 3.43 s per first-of-class). Cause is **CPU oversubscription** — 11 assemblies as concurrent processes, each defaulting xUnit to all 32 cores. The *"22/22 in ~5 s"* also fails checking: **no class here has 22 tests**, and ~5 s is the whole project's isolation wall time.

**Split out as `TEST-3` (P2, bound test parallelism).** Nothing to do in this row.

**(c) The underlying defect, and the real fix: unit tests can reach an ambient `localhost:5000`.** A unit test whose result depends on whether `radio-api` happens to be running on the self-hosted runner is the root problem — **(a) and (b) are both symptoms of a test rig that is not hermetic**, and (a)'s whole flake mechanism is "the hub was actually connected." Stub the hub/config clients in the test rig so no unit test can open a socket to the box.

**Ordering within the row: do (c) first, or at least alongside.** Shipping only (a) and (b) fixes two instances and leaves the class open — the next timing-sensitive test added will rediscover it.

---

### AUD-6 — Output device identity is an enumeration ordinal, so a persisted output preference silently changes which physical device it means.

| Field | Value |
|---|---|
| Status | ✅ [#499](https://github.com/mmackelprang/RTest/pull/499) |
| Plan | _plan TBD (medium — the identifier change is small, the **migration** and the two read paths are where the work and the risk are)_ |
| Spec / handoff | _no spec doc — the diagnosis is in this row_ · provenance: the 2026-08-11 production deploy; enumeration captured from the `radio-api` journal on both days · the pre-existing name-keyed precedent is `AudioOutput:DeviceDisplay:DeviceFriendlyNames` ([`AudioOutputOptions.cs:70`](../../src/Radio.Core/Configuration/AudioOutputOptions.cs)) |
| Depends on | — _(no row dependency; claimable now. **⚠ CLAIM THIS BEFORE `AUD-7` — the ordering is load-bearing, not a preference:** `AUD-7` makes startup **act** on this preference, and acting on an unstable key is worse than ignoring it. See § Dependency / ordering notes. **Same files as `AUD-7`** (`SoundFlowDeviceManager.cs`, `AudioEngineInitializationService.cs`, `SoundFlowAudioEngine.cs`, `DevicesController.cs`) — expect anchors to move if both are in flight. **Same root class as `AUD-2`/`AUD-4`** (an unstable identifier used as a persistent key) but **no file overlap with either**, so it can run alongside them.)_ |
| Branch | `fix/stable-output-device-identity` |

**Output device identity is an enumeration ordinal, so a persisted output preference silently changes which physical device it means.**

**⚠ The diagnosis is complete — do NOT re-brainstorm it. And read the falsification note before anyone "reopens" the 2026-08-10 question; this row is a different claim.**

**The mechanism, verified end-to-end against `main` @ `0b2ebcb`.** `SoundFlowDeviceManager` mints output ids straight off the MiniAudio enumeration index — `Id = $"playback-{i}"` (`src/Radio.Infrastructure/Audio/SoundFlow/SoundFlowDeviceManager.cs:517`, and the sibling at `:695`), where `i` is the raw loop counter over `playbackDevices` (`:498`).

**That string is what reaches storage.** It is persisted to `AudioPreferences:CurrentOutput` from two places — `SoundFlowDeviceManager.SetOutputDeviceAsync` (`:234-238`) and `SoundFlowAudioEngine.PersistActiveOutputAsync` (`src/Radio.Infrastructure/Audio/SoundFlow/SoundFlowAudioEngine.cs:425`) — and read back at startup by `AudioEngineInitializationService` (`src/Radio.API/Services/AudioEngineInitializationService.cs:210`).

**And resolution back to hardware is pure string parsing, not a lookup:** `SoundFlowAudioEngine.GetDeviceIndexById` (`:1030-1043`) checks the `playback-` prefix and returns `int.TryParse(deviceId.AsSpan("playback-".Length))` — **there is no name comparison anywhere on that path.** So the persistent key *is* the ordinal, and any change in enumeration order, or a device appearing or disappearing, silently repoints the preference at different hardware.

**The measurement, on the box across today's deploy restart.** Aug 10 16:17 — `Playback device [0]: "AB13X USB Audio Analog Stereo"`, `[1]: "Built-in Audio Analog Stereo" (IsDefault=True)`. Aug 11 15:04 — `[0]: "Built-in Audio Analog Stereo" (IsDefault=True)`, `[1]: "AB13X USB Audio Analog Stereo"`. The store held **`playback-1`** across both.

**Aug 10 that meant the Soundbar; Aug 11 it means USB Audio Out. Nothing in the store changed — the meaning did.**

**⚠ It is intermittent by nature and will NOT reproduce on demand.** It surfaced only because today's restart happened to reorder enumeration; a plan that budgets for a deterministic repro will not get one. Reordering can be *forced* for a test (unplug/replug the USB DAC, or restart PipeWire) but that is a hardware exercise, not a unit test.

**⚠ THE CODEBASE ALREADY KNOWS ABOUT THIS, AND THE GUARD IT WROTE FOR IT CANNOT FIRE — read this before writing a fix, because the obvious reaction is "there is already a check."** `AudioEngineInitializationService.cs:294-296` carries the comment *"After PipeWire restarts, MiniAudio device indices may shift, causing the wrong device to be selected even though the ID matches,"* followed by a verification block at `:297-330`.

**It is a tautology.** Its "expected" value, `preferredDeviceName`, is derived from the ordinal itself (`:258-262`, `outputDevices.FirstOrDefault(d => d.Id == preferredOutputId)`), and its "actual" value is `currentDevices.FirstOrDefault(d => d.Id == selectedId)` (`:300-303`) where `selectedId` is the same id just written at `:286`.

**Both sides are the same lookup, by the same key, against the same `SoundFlowDeviceManager` cache** — `outputDevices` is `GetOutputDevicesAsync()` from `:142`, and `currentDevices` is the same call again at `:299` — **so `activeDevice.Name` and `preferredDeviceName` are the same string, and the mismatch branch at `:304` does not fire.** If the ordinal has gone stale, the check confirms the *wrong* device against itself and passes. _Stated precisely, because this row must not overclaim the way the comments it is criticising do: the branch is not unreachable in the strict sense — the hot-plug refresh can rewrite `_cachedOutputDevices` between those two reads, and a **reorder inside that window** would make the two sides differ. That is a narrow, unrelated race, not the restart-scale reordering this row is about, and **it is the only path on which the guard can fire at all.**_ Its repair path is dead for a second, independent reason: it calls `_deviceManager.SetOutputDeviceAsync(correctDevice.Id)` (`:317`), which performs no native switch (see `AUD-7`).

**THE STABLE KEY ALREADY EXISTS, IS ALREADY COMPUTED, AND IS ALREADY TRUSTED — this row is largely about promoting it, not inventing one.** `AudioOutput:DeviceDisplay:DeviceFriendlyNames` (`src/Radio.Core/Configuration/AudioOutputOptions.cs:70`, written by `DevicesController.SetDeviceFriendlyName:1016-1021`) is a `Dictionary<string,string>` keyed by **device name**, consumed by `SoundFlowDeviceManager.ApplyFriendlyName` (`:432-451`) on `rawName`.

**That mapping survived the reordering correctly** — `"Built-in Audio Analog Stereo": "Soundbar"` and `"AB13X USB Audio Analog Stereo": "USB Audio Out"` resolved to the same physical devices on both days, which is precisely why the friendly names in the live payload are right while the id underneath them is wrong. The raw name is already carried through the domain model as `AudioDeviceInfo.RawName` (`src/Radio.Core/Interfaces/Audio/IAudioDeviceManager.cs:144`, populated at `SoundFlowDeviceManager.cs:519`).

**Fix direction — persist a stable identifier (the device name, or something more hardware-derived if the implementer can find one that survives a PipeWire restart), and keep `playback-N` as a transient view-model concern that never reaches storage.** The exact identifier is the implementer's call and should be argued in the plan; name-keying is the cheapest option that is already proven on this box, but it is not obviously the best one — device names are not guaranteed unique, and two identical USB DACs would collide where ordinals would not.

**Say which way and why.** **⚠ THREE CONSTRAINTS ON THE FIX, all cheap to miss.**

**(1) The key is polymorphic.** `AudioPreferences:CurrentOutput` holds either a device id **or** one of the virtual-output sentinels `google-cast` / `http-stream` (`SoundFlowAudioEngine.SetActiveOutputAsync:204-206`; the startup branch at `AudioEngineInitializationService.cs:226`). A format change must leave those two values untouched and still distinguishable.

**(2) There are TWO read paths for this preference, not one, and they do not read the same store.** The startup service reads the **config store** (`:210`) and falls back to `IOptionsMonitor` (`:223`), while `SoundFlowDeviceManager`'s constructor restores from `IOptionsMonitor` **only** (`:115-128`, i.e. `appsettings.json:170`, which ships empty). The asymmetry is already commented at `AudioEngineInitializationService.cs:201-203`.

**Both paths must handle a legacy value or the migration is half-applied.** **(3) The API DTO does not carry the raw name** — `DevicesController.MapToDeviceDto` (`:1486-1501`) projects `Id` and the friendly `Name` and drops `RawName` — so surfacing a stable id to the UI is a DTO change plus a `Radio.Web` change, not an infrastructure-only edit.

**⚠ MIGRATION NOTE — REQUIRED, and it is the part with real risk.** Every existing store holds an ordinal.

**A fix must be able to read a legacy `playback-N` without repointing anyone's output on upgrade** — and note the cruel detail: **on the very deploy that ships the fix, the legacy ordinal may already mean the wrong device**, so "resolve the old ordinal and rewrite it as a name" silently canonises whatever the enumeration happens to be at that moment. Decide deliberately between resolving-and-rewriting, and treating an unmigratable legacy value as *no preference* and falling back to the system default; **the second is more honest and the more defensible default, but it will move one user's output once, so say so in the plan rather than discovering it in UAT.**

**⚠ RECORDED SO IT IS NOT REOPENED: this exact fragility was raised as a hypothesis on 2026-08-10 and CORRECTLY FALSIFIED as the cause of the soundbar silence.** The app had opened the right device; the cause was the Cast startup mute, shipped in **#468**.

**That falsification stands — do not let this row be read as overturning it.** This row makes a strictly different claim: not *"this caused that outage"* but *"this fragility has now been observed firing,"* which the 2026-08-10 evidence neither established nor excluded.

**Test gap, stated because the one test that exists gives false comfort:** `tests/Radio.Infrastructure.Tests/Audio/SoundFlowDeviceManagerTests.cs:188-207` (`SetOutputDeviceAsync_SetsSelectedDevice`) asserts only that `GetSelectedOutputDeviceId()` returns the string that was just passed in — **a bookkeeping round-trip that would pass unchanged even if no audio device were ever opened** — and it silently `return`s (i.e. passes) when the runner has no audio hardware (`:194-198`), which is the same non-hermetic pattern `TEST-1` owns.

---

### AUD-7 — The reported active output diverges from where audio physically goes — the output selector cannot be trusted.

| Field | Value |
|---|---|
| Status | ✅ [#500](https://github.com/mmackelprang/RTest/pull/500) |
| Plan | _plan TBD (medium — half (b) is small and shippable alone; half (a) is small in diff and sharp in blast radius, and is gated on `AUD-6`)_ |
| Spec / handoff | _no spec doc — the diagnosis is in this row_ · provenance: the 2026-08-11 production deploy — `/api/devices/output` compared against `pactl` sink state, plus the `radio-api` startup journal |
| Depends on | — _(no **row** dependency in the blocking sense, but **`AUD-6` SHOULD BE CLAIMED FIRST** and half (a) must not ship before it; see the ⚠ above and § Dependency / ordering notes. **Same files as `AUD-6`** — rebase rather than re-deriving anchors. **Also touches `DevicesController.cs`, which `AUD-5` does not**, and `SoundFlowAudioEngine.cs`, where `AUD-5`'s work is confined to `GoogleCastOutput.cs` — so no conflict with `AUD-5`.)_ |
| Branch | `fix/reconcile-reported-and-actual-output-device` |

**The reported active output diverges from where audio physically goes — the output selector cannot be trusted.**

**⚠ Diagnosis complete; do NOT re-brainstorm. This is the half that makes the UI lie, and any fix for `AUD-6` that does not also close this leaves a selector that is still wrong.**

**The observation, live on the box at `0b2ebcb`.** `/api/devices/output` returned `{"id":"playback-0","name":"Soundbar","isActive":false}` and `{"id":"playback-1","name":"USB Audio Out","isDefault":true,"isActive":true}` — while PipeWire had the application's stream on **sink 57, `alsa_output.pci-0000_00_1f.3.analog-stereo`** (the built-in analog, i.e. the Soundbar) and the USB sink (**17449**) `SUSPENDED`.

**Audio was physically reaching the Soundbar while the UI claimed USB Audio Out.**

**⚠ THE MECHANISM IS SHARPER THAN "the two concepts are not reconciled at startup" — read this, because it changes the fix.** It is not that two notions drift apart; it is that **the native device switch is reachable only from the interactive HTTP path.** `SoundFlowAudioEngine.SwitchPlaybackDevice` (`src/Radio.Infrastructure/Audio/SoundFlow/SoundFlowAudioEngine.cs:838`) is the **only** code anywhere that stops, disposes and re-initializes `_playbackDevice` (`:873-883`), and it has **exactly one caller in the solution**: `DevicesController.SetOutputDevice`, fire-and-forget on the thread pool (`src/Radio.API/Controllers/DevicesController.cs:250-254`; grep-verified — the only other reference to `GetDeviceIndexById` is its own declaration).

**The startup path never calls it.** What startup calls instead does nothing native. `AudioEngineInitializationService.cs:286` calls `_deviceManager.SetOutputDeviceAsync(outputToUse)`, and `SoundFlowDeviceManager.SetOutputDeviceAsync` (`:213-244`) **validates the id against the device cache, assigns the `_selectedOutputDeviceId` string, and persists the preference — and touches no audio device.** Then `:337` calls `_audioEngine.SetActiveOutputAsync(outputToUse)`, which is explicit that the swap is somebody else's job: *"The local-device switch (native MiniAudio swap) is the caller's responsibility via `IAudioDeviceManager.SetOutputDeviceAsync` — this gate only owns mute state, virtual-output lifecycle, and persistence"* (`SoundFlowAudioEngine.cs:222-224`).

**That comment assigns a responsibility that the named method does not discharge.** It is the same failure class as the three worked examples in `CLAUDE.md` § Pre-Merge Review, and fixing the wording belongs in whichever PR fixes the behaviour.

**So the device that is actually open is whatever `InitializeAsync` picked** — the system default, selected at `SoundFlowAudioEngine.cs:504-517` and logged as *"Selected system default playback device at index {Index}"*, which is exactly the line the startup journal shows immediately before `SetActiveOutputAsync: "<none>" -> "playback-1"` and `Local output "unmuted"`.

**⚠ CONSEQUENCE THAT SEPARATES THIS ROW FROM `AUD-6`: this defect is DETERMINISTIC, not intermittent.** It fires on **every** restart in which the persisted preference is not the system default — **no reordering required**. `AUD-6` needs the enumeration to shuffle; this one does not. Do not let the two be collapsed into "the same intermittent thing."

**Why the UI reports what it reports.** `isActive` is a string comparison and nothing more: `DevicesController.cs:74-81` computes `isActive = d.Id == _deviceManager.GetSelectedOutputDeviceId()`, i.e. against the same `_selectedOutputDeviceId` field the bookkeeping just wrote. (Note `isDefault` on that payload is *also* derived from the user selection when one exists, `:79-80` — which is why the live capture shows `isDefault:true` on `playback-1` while MiniAudio reports the **built-in** device as the system default. Two different meanings of "default" on one payload; worth tidying here, but it is not the defect.)

**And the truth is not merely unreconciled — it is UNREACHABLE.** `_currentDeviceIndex` (`SoundFlowAudioEngine.cs:44`, assigned at `:543`, `:809`, `:883`) is the only field that reflects the device actually open, and it is **private with no accessor of any kind**, so the API layer could not report the real answer today even if it wanted to. Exposing it (or something derived from `_playbackDevice`) is likely the smallest honest fix for the reporting half.

**FOUR SEPARATE NOTIONS OF "THE OUTPUT DEVICE" EXIST, AND ONLY ONE OF THEM IS REAL** — enumerate them in the plan rather than rediscovering them: **(1)** `SoundFlowAudioEngine._currentDeviceIndex` / `_playbackDevice` — where audio actually goes; set by init and by `SwitchPlaybackDevice`; **private, unexposed**.

**(2)** `SoundFlowDeviceManager._selectedOutputDeviceId` (`:52`) — what `/api/devices/output` reports and what gets persisted; set by startup and by the controller.

**(3)** `SoundFlowAudioEngine._activeOutputId` — the gate's local/Cast/HTTP notion, persisted to the **same** config key as (2).

**(4)** `LocalAudioOutput`'s device id (`src/Radio.Infrastructure/Audio/Outputs/LocalAudioOutput.cs:166`, `:192`) — updated **only** from `DevicesController.cs:229`/`:242`, i.e. the interactive path, so it too is stale after every restart.

**A THIRD SITE SILENTLY REPOINTS WITHOUT TELLING ANYONE, and it is not in the owner's report:** the engine's recovery path re-initializes `playbackDevices[0]` unconditionally and sets `_currentDeviceIndex = 0` (`SoundFlowAudioEngine.cs:805-809`) — so after a device-loss recovery, audio moves to whatever is at index 0 while (2), (3) and (4) all keep reporting the old preference.

**Fold this into the fix or state explicitly that it is out of scope; do not leave it undiscovered.**

**Scope, deliberately not prescribed beyond the two halves:** **(a)** make the startup path actually route to the persisted preference — the obvious shape is to call the same native switch the controller calls, but note it is currently fire-and-forget on a thread pool thread from an HTTP handler and startup wants something ordered and awaited; **(b)** make the reported active output derive from what is actually open rather than from a bookkeeping string, so the two cannot silently disagree again.

**⚠ (a) WITHOUT `AUD-6` IS A REGRESSION, NOT A PARTIAL FIX — this is the single most important sentence on this row.** Making startup honour the persisted ordinal converts a **mis-report** into a **mis-route**: today's store holds `playback-1`, which now resolves to USB Audio Out, so the owner's saved intent of "Soundbar" would be honestly and confidently routed to the wrong hardware.

**Claim `AUD-6` first, or ship (b) alone and hold (a) until the key is stable.**

**⚠ A guard already exists for the neighbouring problem and CANNOT FIRE — do not mistake it for coverage.** `AudioEngineInitializationService.cs:294-330` compares "expected" against "actual" where both are the same lookup by the same key against the same cache; its repair path then calls `SetOutputDeviceAsync`, which does no native switch either. Full reasoning on `AUD-6`; stated here because whoever claims this row will find it first and may conclude the startup path is already verified.

**It is not.** **Test gap, and it is the fifth instance of this repo's comment-accuracy failure class:** `tests/Radio.API.Tests/Services/AudioEngineInitializationServiceStartupTests.cs:79-100` (`StartAsync_PersistedLocalDevice_RoutesThroughGate`) verifies **only** `SetActiveOutputAsync("playback-2")` and asserts nothing about which device ends up open — and its own comment (`:81-83`) says the persisted device must go through the gate *"not just the device-manager swap,"* **naming a swap that does not exist.** A test whose comment describes behaviour the production code never had is worse than no test: it makes the gap look covered. Any fix here must add an assertion about the **native** target, and correct that comment.

**⚠ OWNER / UAT NOTE — the evidence above is a snapshot as of `0b2ebcb`, and the owner is about to change it on purpose.** Hands-on UAT will re-select "Soundbar" by hand, which writes `playback-0` and makes the UI truthful again for the current enumeration.

**Do NOT read a later truthful `/api/devices/output` as evidence this row is fixed or was never real.** The only condition under which it fires is a **restart** with a persisted preference that is not the system default — so verification means: set a non-default output, restart `radio-api`, and confirm with `pactl list sink-inputs` that the app's stream is on the sink the UI names.

**Do not deploy or restart anything on the box to write this row's plan.**

---

### AUD-3 — Close the Cast connect/teardown data race — not just its observable outcome.

| Field | Value |
|---|---|
| Status | ✅ [#468](https://github.com/mmackelprang/RTest/pull/468) |
| Plan | _no plan was written — and deliberately so: the fix landed inside #468 at the owner's direction rather than as its own cycle_ |
| Spec / handoff | _no spec doc — the diagnosis is in this row_ · merged evidence: `47da897`, `1fded0c`, `tests/Radio.Infrastructure.Tests/Audio/Outputs/GoogleCastOutputConcurrencyTests.cs`, `tests/Radio.Infrastructure.Tests/Audio/SoundFlowAudioEngineActiveOutputTests.cs` |
| Depends on | **PR #468 — ✅ merged `8b1ce0a`.** _The 🔒-on-a-PR deviation this row carried is now closed; it never had to resolve either way, because the blocker and the fix turned out to be the same PR._ |
| Branch | `fix/cast-connect-teardown-race` _(never used — shipped on `fix/cast-startup-mute-rollback-and-source-teardown`)_ |

**Close the Cast connect/teardown data race — not just its observable outcome.**

**✅ SHIPPED 2026-08-11 in PR #468, merge commit `8b1ce0a` (commits `47da897` "close the Cast connect/teardown data race" + `1fded0c`).** _This row was written as 🔒-on-#468 while #468 was open and scoped to the observable outcome only. The owner then directed the race be closed **before** #468 merged, and it was — so #468's final merged diff is materially larger than the one this row was written against.

**The diagnosis below is preserved verbatim as the record of what was wrong; the ✅ VERDICT block after it records what actually landed and what did not.**_

**The race.** The Cast connect path calls `_castOutput.InitializeAsync` / `ConnectAsync` / `SetStreamUrl` / `StartAsync` **without holding `SoundFlowAudioEngine._activeOutputLock`** (`src/Radio.Infrastructure/Audio/SoundFlow/SoundFlowAudioEngine.cs:58`), while the teardown path `TearDownCastOutputAsync` (`:303-330`) manipulates the **same** `GoogleCastOutput` instance. `GoogleCastOutput` has **no synchronisation over its connection state**: `_client` and `_connectedReceiver` (`src/Radio.Infrastructure/Audio/Outputs/GoogleCastOutput.cs:29-30`) are reassigned from at least three places (`:142-150`, `:437-444`, `:514-520`), and the type's only lock is `_debounceLock` (`:48`), which guards something else entirely. Connect and teardown can therefore interleave on an unsynchronised client handle.

**⚠ Citation caveat — the method name in the session record only exists on #468's branch.** `TryConnectCastAsync` is `src/Radio.API/Services/AudioEngineInitializationService.cs:499` on `fix/cast-startup-mute-rollback-and-source-teardown`; on `main` @ `c129e0d` the same path is **still inline** at `AudioEngineInitializationService.cs:405-452`. This row is written against the post-#468 shape because that is where the fix lands — **re-site the anchors when you claim it** rather than trusting either set. _**Resolved 2026-08-11:** #468 merged, so the branch-only shape **is** `main` now — `TryConnectCastAsync` is at `AudioEngineInitializationService.cs:499` on `8b1ce0a`, confirmed. The caveat is retained because it is the reason the citation was correct in the first place._

**What #468 does and does not do, stated so its merge is not misread as closing this:** it adds a post-`StartAsync` teardown guard, which closes the **observable outcome** (the engine no longer leaves local output muted behind a Cast connect that did not survive) — **the underlying race is untouched.**

**Why this is its own cycle rather than a fix-up on #468:** doing it properly means the connect path runs under the same lock the teardown path uses (or `GoogleCastOutput` grows its own state lock), which **changes the engine's output-coordination API** and ripples into `AttachOutputCoordination` (`SoundFlowAudioEngine.cs:171`) and every caller.

**And it wants hardware UAT, not a desk fix** — a real Chromecast, deliberate connect/disconnect churn during startup, and the `/stream/audio/mp3` path exercised while teardown runs. Budget for time on the box.

**— END OF THE 2026-08-10 DIAGNOSIS. What follows is the 2026-08-11 verdict, read off the merged diff at `8b1ce0a` rather than off the merge report. —** **✅ VERDICT: fully satisfied on the code. Recorded here so nobody re-derives it.** The fix took the **second** of the two options this row itself named — *"or `GoogleCastOutput` grows its own state lock"* — precisely because the first (running the connect under `_activeOutputLock`) would convert the race into a multi-second hang on the output picker: a Cast connect can park for tens of seconds inside SharpCaster calls that do not observe cancellation.

**No lock is held across any network call.** **(1) `GoogleCastOutput` gained `_lifecycleLock` (`:39`) + `_connectionGeneration` (`:45`).** All three reassignment sites this row cited are now inside it — `InitializeAsync` (`:179-190`), the new `TryPublishConnectionAsync` (`:599-623`), and `DisconnectAsync` (`:643-655`) — plus `DisposeAsync` (`:1651-1663`) and a snapshot read in `StopAsync` (`:930-937`).

**Six critical sections, all await-free**, all plain field/auto-property swaps (`Name` and `ConnectedDevice` are auto-properties with no side effects — checked, because a setter that re-entered the engine would break the stated lock order).

**(2) The NRE mechanism this row named is structurally eliminated, not merely guarded.** The old code stored the resolved receiver in `_connectedReceiver` and dereferenced it after a teardown had nulled it; `ConnectAsync` now resolves into a **local** `ChromecastReceiver? receiver` and snapshots the client, so the long network work operates on values a concurrent teardown cannot touch. Teardown **preempts rather than queues**: `DisconnectAsync` bumps the generation and takes the state out from under an in-flight connect *first*, then does its network work on the snapshot. A connect that lost re-validates at publish, disconnects what it built, and hands the state machine back.

**(3) The engine API change this row predicted landed** — `BeginCastConnectAsync` (`SoundFlowAudioEngine.cs:361`) / `TryCommitCastConnectAsync` (`:387`) over `_castConnectEpoch` (`:65`), bumped inside `SetActiveOutputAsync` under the existing `_activeOutputLock` (`:58`, unmoved). The commit **re-checks the epoch and tears Cast down under a single acquisition**, replacing the check-then-act (a `_localFallbackApplied` flag read, then an action) that had a window between the two steps. It did **not** ripple into `AttachOutputCoordination` (`:173`) as this row guessed it would — the epoch handshake sits beside that API rather than through it.

**(4) One real defect was found in the race fix itself and fixed before merge (`1fded0c`), and it is worth knowing about because it was worse than the race:** `ConnectAsync` sets `State = Connecting` on entry and the new discard-on-supersede branch returned without resetting it — and `Connecting` is a dead end for this class (`ConnectAsync` requires Ready/Stopped, `ValidateCanInitialize` accepts only Created/Error), so the **first** teardown-during-connect would have made Cast permanently unusable until process restart. Losing that race is the *normal* outcome of the startup auto-connect rolling back, not an edge case. The branch now sets `State = Ready`.

**⚠ THREE THINGS THIS ROW ASKED FOR DID NOT SHIP. Do not record them as done.** **(a) The hardware UAT this row explicitly demanded never happened.** #468 added **zero** files under `docs/` — no UAT report, no ADR — and its verification is desk-only: a deterministic `internal` hook plus a real loopback listener, and a substituted transport. No real Chromecast, no connect/disconnect churn on the box, no `/stream/audio/mp3` exercised during teardown.

**This is the GV-8 `M-1` situation again** (see that row's ⚠ and § Dependency / ordering notes) — shipped, unit-pinned, **live-unverified**. It is cheap to close opportunistically and needs no cycle: switch the output picker away from Cast while a startup auto-connect is mid-flight and confirm Cast neither wedges at `Connecting` nor streams alongside the soundbar.

**(b) The service-level commit call is untested.** `AudioEngineInitializationServiceStartupTests` builds the service with `new Mock<IAudioEngine>()` (`:381`), while **both** epoch call sites gate on the concrete type — `_audioEngine is SoundFlowAudioEngine` at `AudioEngineInitializationService.cs:522` (capture) and `:569` (commit). So `castEpoch` is `null` in **every** test in that file and the commit branch is unreachable there. The engine methods have four direct tests in `SoundFlowAudioEngineActiveOutputTests`; it is the **wiring between them that is unpinned**, and a refactor that dropped either `is` check would pass the whole suite.

**(c) Closing the test gap cost two `internal` seams** — `ConnectRaceHookForTests` (`GoogleCastOutput.cs:124`) and `ConnectTransportOverrideForTests` (`:139`), the second added only because the first could not reach the succeeded-then-lost path offline. Genuine design debt, and the **second** time this codebase has bought coverage with a seam — folded into `TEST-2` as a pattern rather than left as an incident.

> _Anchors re-derived 2026-09-08. **Residue (c) is DISCHARGED by `TEST-2`** — labelled per ADR-030, and the third seam it names (`ApplyDeferredCaptureState`) was retired outright rather than labelled. **(a) and (b) remain open.**_
>
> ⚠ _These anchors moved **twice** and the first correction was stale before it merged. They read `:54`/`:64` (the original `AUD-3` text), were re-derived to `:120`/`:130` against `main` at `a529ccf7`, and then **`TEST-2`'s own diff moved them again to `:124`/`:139`** — because the thing that row did to those two members was lengthen their doc comments, which pushes the declarations down. Caught before merge only because the seam census recounted them independently. ⭐ **A correction derived before a change and applied after it is not a correction** — re-derive an anchor against the tree you are actually shipping, not the one you planned against._

**Two smaller observations, recorded because they are the kind of thing that decays into a bug:** the class comment at `GoogleCastOutput.cs:32` claims `_lifecycleLock` *"guards every read/write of `_client` / `_connectedReceiver` / `ConnectedDevice`"* — **it does not**; roughly twenty reads remain outside it (`:698`, `:710`, `:776`, `:781`, `:800`, `:1044`, `:1173`, `:1230`, `:1479`, `:1566`, `:1591`, `:1622`, …). The design is still sound *only because* `_client` is deliberately never nulled after first assignment — `DisposeAsync` says so in as many words at `:1656-1659` — so the `_client!` dereferences cannot NRE.

**But the comment asserts an invariant the code does not hold, and the next person to null `_client` anywhere will believe the lock protects them.** That is the same trap as `AUD-4`'s *"Removed audio source … from mixer"* log. Second: `ConnectAsync` threads the client **snapshot** into `SubscribeToReceiverStatus(client)` — a parameter added by this very fix, documented at `:1436-1441` — and then immediately calls `SyncInitialVolumeAsync()` with no argument, which reads the `_client` **field** at `:1479`. One of three sibling call sites was left on the field. Low severity (post-publish the two agree unless something superseded again) and a one-line change; **noted, not queued.** _**⚠ BOTH of those two closing observations have since resolved — updated 2026-08-11 (second pass), and this is the only edit made to this ✅ row.**_ _**(1) The over-claiming class comment is FIXED.** PR #473 (`0870410`) rewrote it: it now states that the lock serializes the connection-state **swaps** and explicitly says an earlier revision claiming it guarded every read *"never did, and believing it makes the unlocked dereferences look safer than they actually are."* It goes further than this row asked, writing the **precondition** that licenses the unlocked reads (`_client` is never set back to null) directly into the file.

**Worth knowing how it was caught, because the lesson is not the one it looks like:** #473's own **first draft of the corrected comment over-claimed in turn** — it said "never a null one," when the field is in fact null before the first `InitializeAsync` — and only a reviewer briefed to actively **falsify** the comment caught that. Reviewing a comment for plausibility is not the same as checking it against the code.

**That is now a standing checklist item in `CLAUDE.md` § Pre-Merge Review**, where this row's `AUD-4` cross-reference is cited as one of its three worked examples._ _**(2) The `SyncInitialVolumeAsync()` field-read observation has been superseded by a real defect one step downstream — now `AUD-5`, and the honest note is that this row under-read it.** This row called it "low severity, a one-line change, noted not queued," and **for the field read itself that verdict still holds** — #473's precondition block establishes why the unlocked read is safe.

**But the assessment stopped at the read.** What #473's review then found is that the same method's **success path fires `CastVolumeChanged`**, whose sole subscriber sets *and persists* `AudioManager.MasterVolume`, with **no generation re-check between the status response and the event fire** — so a teardown landing in that window persists the volume of a superseded connection.

**That is a user-visible, persistent-state defect, not a cosmetic inconsistency, and it PREDATES #468** (`b420edc`, 2026-02-11) — so it is neither this row's residue nor a regression from this row's fix.

**See `AUD-5`.** ⚠ **Note the anchor:** the `:1479` cited above is pre-#473; that read is now at `:1545`, along with every other anchor in this row's `GoogleCastOutput.cs` citations, which shifted **+66** uniformly. Those citations have been left as written because they are the historical record of what #468 fixed — **re-site them against `main` before reusing any of them.**_

---

### KIOSK-2 — Three desktop icons, one repair-and-open action.

| Field | Value |
|---|---|
| Status | ✅ |
| Plan | [`plans/.../kiosk-desktop-launcher.md` § Part B](../superpowers/plans/2026-08-18-kiosk-desktop-launcher.md) |
| Spec / handoff | [handoff](../design-handoffs/HANDOFF-kiosk-desktop-launcher.md) |
| Depends on | [#480](https://github.com/mmackelprang/RTest/pull/480) |
| Branch | `feat/kiosk-desktop-launcher` |

**Three desktop icons, one repair-and-open action.** Four hand-drifted icons become three, and **Radio Console** becomes the single *make-everything-right* tap: probe `radio-api` / `radio-web` / `rotary-phone` / the GV bridge in parallel (≤2s), start whatever is down in dependency order, then open the kiosk.

**⚠ TWO RULES INVERT THE WHOLE DESIGN IF GOT WRONG, and both are the reason this can ever be silent.** (1) **The kiosk browser is the SUBJECT of the action, not a reported component.** The desktop is only visible *when the kiosk is closed*, so the kiosk is **always** down when the icon is tapped — if starting it counted as a repair, the dialog would fire on **every single tap** and the silent path would never happen. (2) **Google Voice auth is dead ~9 minutes in every 20 by design, and that is deliberately NEVER reported.** `available` / `degraded` / `cookiesValid` on `/api/gvbridge/status` are **liars** (captured reading healthy while both SMS endpoints returned hard 502s); `psidtsAgeSeconds` is the only honest field and is a live blackout clock — `<660` healthy · `660–1200` **normal trough, silent** · `>1200` or absent = the refresh cycle itself stopped. A naive "is Google OK?" check answers *no* on ~45% of taps, and **a status surface that cries wolf is worse than no status surface**. Owner approved the **stateless `>1200` probe** (§11 Q3, no Architect escalation) and confirmed the field live: `psidtsAgeSeconds: 310`. When something *did* need fixing, one zenity dialog reports **all four** components using the corpus's existing `[label][value][pill]` grammar and `--signal-*` hex values, in three tiers mapped onto `--info` / `--warning` / `--error` — **no new severity vocabulary is invented** (two new pill *labels* are: `Starting` and `Needs sign-in`, both justified in handoff §9). Started-for-you auto-closes in 10s; degraded waits for a tap; hard failure **holds the kiosk back** and offers `Try again` / `Open anyway`.

**Two ordering rules that are easy to get backwards:** on the success path the kiosk launches **before** the dialog (Wayland stacking is decided by launch order, so a dialog raised first is swallowed by the fullscreen kiosk), and on the error path the kiosk is **held back** (the error dialog carries the only explanation plus the retry). Also: `Exit Browser` → **`Exit to Desktop`** (§11 Q1 approved), scoped to the kiosk profile so the GV bridge survives — today's `pkill -f chrome` kills it and nothing restarts it on demand; **`Shutdown System` gains a confirm that never auto-proceeds** (§11 Q2 approved, overriding the earlier "leave as-is") — GNOME's own confirm carries a **60-second countdown and then powers off by itself**, so an accidental tap plus walking away powers the box off anyway; and the **Anderson Console mark finally ships** (`branding/favicon.svg`, unwired until now) to `~/.local/share/icons/radio-console/` referenced by **absolute path** — a theme name is precisely what failed here (`Icon=audio-radio` exists in no installed theme and silently resolved to a generic document glyph).

**⚠ The in-app Blazor favicon (`App.razor:9`) is explicitly OUT OF SCOPE** — the owner deferred it to its own pass because `--kiosk` hides the tab strip entirely, so it is never visible on the appliance. Do not "finish the job" by changing it here.

**⚠ Cross-repo boundary: `gv-bridge-ensure.sh`, its watchdog and its nightly timer are ROTARYPHONE-OWNED and are being brought under version control in that repo RIGHT NOW.** This row **invokes and probes only** — it must never own, reimplement, edit, install or `pkill` bridge startup; the script is resolved from a candidate list at runtime because the canonical path may move.

**Three prerequisites, not polish:** 56px GTK buttons (GTK's ~34px default is under the 48px touch floor — **if the override cannot be made to work, say so rather than shipping 34px**), the `chmod 755` fix (`KIOSK-1`), and re-running `setup-kiosk.sh` **on the box** — merging alone changes nothing.

**Testability is designed in because the box cannot be screenshotted** (Shell screenshot API + `GetWindows` are `AccessDenied` on GNOME 46; `gnome-screenshot`/`grim`/`scrot` absent): `radio-console-open` ships `--print-status`, `--dry-run` and `--dialog-demo` so every tier decision is verifiable over SSH, leaving only two checks that genuinely need the owner's eyes. Plan Tasks **B1–B8**.

---

### ENC-4 — `EncoderHud` — every knob visible within 100 ms, on every route.

| Field | Value |
|---|---|
| Status | ✅ |
| Plan | [`design/plans/ENC-4-encoder-hud.md`](../design/plans/ENC-4-encoder-hud.md) |
| Spec / handoff | [punch list §3.0 `ENC-4`](../handoffs/HANDOFF-GA-PUNCH-LIST.md) · [encoder handoff Rev 3 §6](../design-handoffs/HANDOFF-rotary-encoder-mapping.md) |
| Depends on | **✅ met** — `ENC-1` [#498](https://github.com/mmackelprang/RTest/pull/498) and `ENC-3` [#511](https://github.com/mmackelprang/RTest/pull/511) both merged |
| Branch | `fix/enc-4-review-findings` |

**`EncoderHud` — every knob visible within 100 ms, on every route.** 🔴 **P0, and the defect the whole encoder design handoff exists to fix.** Two of the four knobs currently produce **no visible evidence that anything happened**, and one changes the machine's entire behaviour from an invisible internal counter — a knob that acts silently is worse than a knob that does nothing, because the user's response to silence is to turn it further. Scope: one component, **two hosts** (`EncoderHud.razor` in `MainLayout` for normal routes, again inside `Sleep.razor` with `Variant="Sleep"`, because `/sleep` is on `EmptyLayout` and `MainLayout` is not in that tree).

**Geometry is the whole trick** — the HUD divides 1920 px into quarters (centres 240 / 720 / 1200 / 1680) and renders the active knob's card in its own quarter, so something lights up above the knob that was turned. Built from three pieces already in the tree: the **unused** `.snackbar-enter` / `.snackbar-exit` primitives (`design-system.css:1218-1219`), the `GainPopoverService` layout-root hosting pattern, and `SourceBubble`.

**No new design tokens** (handoff §6.9 — no `--hud-*` anything). Plus **host-side long-press synthesis** at 600 ms with a ring from 300→600 ms (the protocol has no long-press gesture; this is synthesised from press/release edges), which also moves the short press **from press to release**; and **`ENC-4b`** — turning the volume knob while muted unmutes and applies the delta in the same frame, which the Designer calls "the most important small rule in this document".

**`ENC-4a` (the persistent topbar `MUTED` chip) already shipped** as [#493](https://github.com/mmackelprang/RTest/pull/493) and is the pattern to follow for cross-route persistence, **not work to redo**.

⛔ **Does NOT remap the router's index→handler table** (still `0=Volume 1=Tuning 2=Source 3=Visualization` against a cabinet reading VOLUME / SOURCE / PRESETS / TUNING) — index 0 is VOLUME under both, so the dangerous knob is already right, and the remap belongs with `ENC-5`/`ENC-7` which introduce the handlers it would point at.

⛔ Does not build the selector overlays, the three-state wake model, blanking, or the `MEMORY`→`PRESETS` rename. 17 tasks, 6 phases, ~49 new unit/bUnit tests, and a browser Test Plan Tester can drive.

---

### ENC-4c — The `EncoderHud` geometry rotation — `ENC-4` shipped it on the wrong axis.

| Field | Value |
|---|---|
| Status | ✅ |
| Plan | [handoff §6 Rev 5](../design-handoffs/HANDOFF-rotary-encoder-mapping.md) · [`design/plans/ENC-4-encoder-hud.md`](../design/plans/ENC-4-encoder-hud.md) (geometry sections superseded) |
| Spec / handoff | [encoder handoff Rev 5 §6.1, §6.2, §6.7, §6.9, §6.10](../design-handoffs/HANDOFF-rotary-encoder-mapping.md) · [`design/hardware/front-panel-layout_4.svg`](../../docs/hardware/front-panel-layout_4.svg) |
| Depends on | **✅ met** — `ENC-4` shipped |
| Branch | `fix/hud-vertical-geometry` |

**The `EncoderHud` geometry rotation — `ENC-4` shipped it on the wrong axis.** ⚠ **Not a redesign and not a re-plan: every design question was closed before this row was claimed** (handoff Rev 4 §6.2 corrected the geometry against the owner's as-built drawing; Rev 5 closed the collisions, the centring, the keyframe exception and the phase contract). `ENC-4` divided the **1920 px width** into quarters at `left: 240 + index * 480`, which is right for four knobs in a **row beneath** the display. The drawing puts them in a **vertical column to the LEFT of the LCD**, uniform 29.63 mm pitch, 15 mm diameter, on a 406.4 × 152.4 mm panel — so the axis was wrong and all four constants with it. Cards now anchor to `left: 24px` and band down the **720 px** axis at **90 / 270 / 450 / 630**, the measured projections (93.05 / 271.02 / 448.98 / 626.95) deliberately rounded: 3.05 px of worst-case deviation is 0.508 mm on the panel against a nearest wrong band 178 px away, and *“93.05 reads as a measurement and invites the next reader to re-measure or round it; 90 reads as a layout decision.”* **The bands, the engraved names and the index→knob mapping have ONE definition** — `Radio.Core.Configuration.FrontPanelGeometry`, citing `design/hardware/front-panel-layout_4.svg` — because §6.2 names four surfaces that need them and this repo has already paid once for a value defined in three places. Three mechanics changed with the axis: `margin-left: -180px` has **no vertical twin** (card height varies — measured on the box, 178.5 px volume vs 92.5 px frequency and 113.5 px track), so the card is vertically centred on its band and **clamped ≥ 8 px inside the viewport** — load-bearing, since the measured 178.5 px card centred on band 90 would span y 0.75–179.25, i.e.

**off the top of the viewport**, and on band 630 would come within 0.75 px of the bottom; the clamp engages on exactly those two bands and nowhere else, moving the card 7.25 px — expressed on the independent `translate` property so the entrance animation cannot drop it (verified mid-animation on the appliance); `snackbarSlideIn`'s `translateY(100%)` points the wrong way for a left-anchored card, so §6.1's **declared, narrow** mirrored keyframe pair is implemented as declared (⚠ **a Polisher must read `.encoder-hud-enter` as declared, not as drift**); and §6.10's phase contract is **four explicit arms, not three** — an unrecognised phase is *not holding* (it renders nothing, and a true `IsHolding` suspends the dismissal timer and strands a card forever), while **`"Value"` keeps preserving `IsHolding`** or a turn mid-hold collapses the progress ring.

⛔ **Occlusion was decided, not redesigned:** transient occlusion accepted on every band, no position / width / z-order change — per-route suppression and z-order yielding were rejected because they violate the handoff's own principle 2.

⛔ Does not remap the router's index→handler table; that is still `ENC-5` / `ENC-7`.

✅ **SHIPPED** — unit suite green, UAT on the box at 1920×720, pre-merge review clean.

---

### ENC-5 — The SOURCE overlay, the shared selector component, and the router remap.

| Field | Value |
|---|---|
| Status | ✅ |
| Plan | [`ENC-5-source-overlay.md`](../design/plans/ENC-5-source-overlay.md) |
| Spec / handoff | [rotary-encoder-mapping §4.4 · §6.6 · §6.2](../design-handoffs/HANDOFF-rotary-encoder-mapping.md) |
| Depends on | **`ENC-4`** (hard — mounts into its seam and edits its files) |
| Branch | — |

**The SOURCE overlay, the shared selector component, and the router remap.** 🔴 **P0.** The SOURCE knob today moves an invisible counter and logs at Debug; this row gives it a screen. Centred overlay, ~440 px, **preview-then-commit** — ⛔ do **not** "simplify" to live-commit-per-detent, which would tear down and stand up an audio source at every detent, straight into the capture-lifecycle and `autoSwitchOnConnect` bugs.

**Press is one rule, not two:** press commits the highlight, so with the overlay closed it commits what is already playing — which changes nothing and opens the overlay showing you where you are. That is what makes a mis-grab free. All five states ship: A preview · B dimmed **with a reason** (reusing `SourceBubble`'s `" · offline"` idiom) · C a press on a dimmed row flashes amber 1.5 s and **leaves the overlay open**, never a silent no-op · **D in-flight spinner · E failure card** — D and E are not optional polish, because an overlay that dismisses into silence is how a person concludes the knob is broken and starts pressing repeatedly, which is the input pattern that provokes the capture-lifecycle bug.

**D7 folded the radio bands in and that is where 2–3 d became 5–6 d:** committing a band while radio is *already active* is a **BAND CHANGE, not a source switch** (`SetBandAsync`, no teardown, no spinner, no fade, restore that band's last-tuned frequency); committing one from another source does both and *is* a real switch; the current-marker tracks the active **band**, so on AM row 2 is marked; and the knob and `RadioControlPanel`'s band pills must be one state.

⭐ **This row also carries the router remap** — see the ordering note below; it ends at `0 = VOLUME · 1 = SOURCE · 2 = Visualization (seat-warmer) · 3 = TUNING`.

**Five deviations are declared in the plan's §0.4** and every one is a case where the handoff assumed something the tree does not have — most importantly **no tuner reports which bands it supports**, so the plan adds `IRadioControl.SupportedBands` with a default interface implementation.

**Two findings correct the row's own text:** `RadioControlPanel` **already** subscribes to `RadioStateChanged`, so the one-state rule is met today and the task is a regression guard rather than a rebuild; and **`ENC-9a` did not remove `VisualizerPanel`'s local `_currentMode`** — it added the missing subscription — so the template is "one authoritative owner + typed broadcast + a component that re-syncs without echoing", not "no component may hold a copy".

**Builds the shared component `ENC-7` consumes** — row model, preview machine, overlay, CSS, wire format, and the seven-row window SOURCE does not need.

✅ **SHIPPED** — [#536](https://github.com/mmackelprang/RTest/pull/536). End state `0 = Volume · 1 = SOURCE · 2 = Visualization · 3 = Tuning`; index 2 is `ENC-7`'s.

⚠ **`ENC-7` inherits three things:** the shared `EncoderSelectorOverlay` is consumed unchanged (its only parameter is the payload — adding a `ListKind` would undo "one component, two lists"); the plan's **44 px preset-row modifier was deliberately not built**, because nothing could apply it without that forbidden branch, so add it beside the caller that needs it; and the Settings page's cabinet-mismatch warning is now computed per knob, so `ENC-7` should not need to touch it.

⚠ **Pre-merge review found two HIGH defects** (the State D spinner dismissed itself at 1500 ms mid-switch; the no-tuner band list was cached permanently), both fixed with regression tests.

⚠ **UAT H2 passed — zero new xruns across 1,664 tuner calls — but measured ~52 ms per tuner step**, so an 8-step detent is ~416 ms and a hard flick tunes for ~6 s after the hand stops; logged in `design/FUTURE-WORK.md`, not changed here.

---

### ENC-7 — The PRESETS knob: recall and save on the existing bank, and the last remap.

| Field | Value |
|---|---|
| Status | ✅ [#541](https://github.com/mmackelprang/RTest/pull/541) |
| Plan | [`ENC-7-presets-knob.md`](../design/plans/ENC-7-presets-knob.md) |
| Spec / handoff | [rotary-encoder-mapping §4.3 · §4.4 · §6.6](../design-handoffs/HANDOFF-rotary-encoder-mapping.md) |
| Depends on | **`ENC-5`** (hard — consumes its component and remaps the index it parks) |
| Branch | [#541](https://github.com/mmackelprang/RTest/pull/541) |

**The PRESETS knob: recall and save on the existing bank, and the last remap.** 🔴 **P0.** Turn moves a highlight through the saved-station bank and **nothing plays**; press = **Recall** (switch source *and band* if needed, tune, play — **not** scoped to the active source, which is what keeps the knob alive from Bluetooth or Phono); long-press 600 ms = **Save to the next free slot, never overwrites**. Empty state is instructional — `NO STATIONS SAVED` / `hold this knob to save what's playing` — so the knob teaches its own use.

⚠ **The bank is not the shape the punch list describes, and this is the biggest finding: there are no 7 slots.** `RadioPresetService.MaxPresets` is **50** globally; `RadioPreset` has **no** `SlotNumber` and neither does the SQLite table — the slot is a per-band ordinal re-derived per request in `RadioController.GetPresets:585-589`; there is **no next-free-slot logic** because gaps cannot exist (deleting slot 2 of 3 renumbers the survivor). The design survives intact and is simpler — "never overwrites" is free because no overwrite path exists, and `PRESETS FULL` is kept verbatim while being honestly noted as a message that will essentially never fire.

⭐ **But one case the handoff does not cover fires constantly:** holding on a station already saved throws a duplicate error, and silence there is the same defect this arc exists to fix — the plan adds **`ALREADY SAVED · slot NN`** and flags it as an addition to the spec, not an interpretation.

⚠ **Recall cannot use `POST /api/radio/presets/{id}/load`** — it returns 400 `"Radio is not the active source"`, which is exactly the case the knob exists to serve; recall is implemented server-side instead.

⚠ **`IRadioPresetService` is scoped and the router is a singleton** — reach it through `IServiceScopeFactory`, never a constructor injection.

⭐ **The on-screen bank is renamed `MEMORY · n saved` → `PRESETS · n saved`** because the cabinet is engraved PRESETS.

**This is a DELIBERATE, DECLARED deviation** from [`HANDOFF-saved-station-display.md`](../design-handoffs/HANDOFF-saved-station-display.md), recorded in Rev 3's header, in Designer §4.4 and in punch-list §6 precisely so a later consistency pass does not revert it — **Builder must put it in the PR body and Polisher must not flag it as drift.** One functional line (`RadioControlPanel.razor:249`), one test (`RadioControlPanelTests.cs:835`) and ten stale comments; scope the verification grep with `--glob '!**/bin/**' --glob '!**/obj/**' --glob '!.claude/worktrees/**'` or it reports ~90 false positives from generated XML docs and stale agent worktrees. **Ends the remap at `0 = VOLUME · 1 = SOURCE · 2 = PRESETS · 3 = TUNING`** — matching the escutcheon and what `ENC-11` has pushed to the device since #509. **Consumes `ENC-5`'s component unchanged; the Web side of this row is one string.**

---

### ENC-8 — The encoder Settings surface, and the stale docs behind it.

| Field | Value |
|---|---|
| Status | ✅ [#527](https://github.com/mmackelprang/RTest/pull/527) |
| Plan | [`design/plans/ENC-8-encoder-settings-surface.md`](../design/plans/ENC-8-encoder-settings-surface.md) |
| Spec / handoff | [punch list §3.5 `ENC-8`](../handoffs/HANDOFF-GA-PUNCH-LIST.md) · [encoder handoff Rev 3 §7.7–§7.8](../design-handoffs/HANDOFF-rotary-encoder-mapping.md) |
| Depends on | **✅ met** — `ENC-1`, `ENC-2` and `ENC-11` all merged (O10). Not blocked by `ENC-4`, but shares three files with it (`RotaryEncoderActionRouter.cs`, `AudioServiceExtensions.cs`, the `ApiModels.cs` tail) — expect to rebase. |
| Branch | [#527](https://github.com/mmackelprang/RTest/pull/527) |

**The encoder Settings surface, and the stale docs behind it.** 🔴 **P0. `ENC-11`'s tiered fault model works and is verified on hardware — this is the half that lets anyone diagnose it.** Four cards under System Config → Integrations → Rotary Encoders: **Status** (connection, config tier, last verified, last saved-to-device with a staleness comparison); **Device configuration** (read-only, every field × 4 encoders, labelled by cabinet name `VOLUME · SOURCE · PRESETS · TUNING` and **never by index**, each row showing whether the device agrees); **Direction** (four `Reverse` toggles — the one editable thing; toggling pushes immediately and marks the flashed copy stale); **Actions** (`Save to device`, `Re-apply settings`, `Reset counters`).

⛔ **Factory reset is deliberately absent and a test pins it absent** — it would put the device on defaults where one volume detent spans the full range.

⚠ **The `Save to device` copy is load-bearing and a reviewer should treat a mismatch as a defect:** flash holds exactly the operating configuration, i.e. exactly what the screen shows — enforced structurally (screen, push and flash read one object from one call) and pinned by a test, not left to care. Underneath it: an `IRotaryEncoderProvisioning` facet on the same `HidRotaryEncoderService` instance, retained sent/read-back state and timestamps, **the first code in this repo that ever sends `SaveConfig` (0x01)**, staleness decided by comparing a stored SHA-256 of the flashed bytes rather than inferred from a timestamp, and a maintenance channel that writes under a lock while the read loop stays the only reader. The mapping table is served **from the router** so it cannot drift again — one array that both dispatch and display read, which makes `ENC-5`/`ENC-7`'s remap a one-line edit. Plus the doc fixes: `INTEGRATIONS.md:22-26` (wrong 8-byte report format, superseded by `ENC-1`), `:125` (swap-the-A/B-pins advice, superseded by `reverse`), `:80`/`:95` (`TuningStepKHz` — deleted from code by #490, still documented), `:88` (`Enabled` documented as defaulting `false`; it is `true` since `ENC-0`), `:5` (“all integrations are disabled by default”), and `CLAUDE.md`'s MudBlazor claim. `VolumeStepPercent`'s duplicate **editable** numeric is deleted; the value itself is kept (the router reads it every detent) and relocated read-only into card 2.

**20 tasks, 5 phases, a hardware gate at Task 4, and a 16-step browser Test Plan at 1920×720.**

---

### ENC-12 — Tiered config-fault surfacing — giving `ENC-11`'s safety response a voice.

| Field | Value |
|---|---|
| Status | ✅ [#535](https://github.com/mmackelprang/RTest/pull/535) |
| Plan | [`design/plans/ENC-12-config-fault-surfacing.md`](../design/plans/ENC-12-config-fault-surfacing.md) |
| Spec / handoff | [punch list §3.5 `ENC-12`](../handoffs/HANDOFF-GA-PUNCH-LIST.md) · [encoder handoff Rev 3 §7.4/§7.6](../design-handoffs/HANDOFF-rotary-encoder-mapping.md) · [bell-failure handoff §3.7](../design-handoffs/HANDOFF-bell-failure-surfacing.md) |
| Depends on | **✅ met** — `ENC-8` [#527](https://github.com/mmackelprang/RTest/pull/527) and `ENC-4` / `ENC-4c` all merged. |
| Branch | — |

**Tiered config-fault surfacing — giving `ENC-11`'s safety response a voice.** 🔴 **P0, and the row that closes the encoder arc's worst silence.** When a safety field does not read back, the host **already** drops the volume knob's per-event clamp from 6 units to 2 and holds it there until a push verifies. That response is real, correct, verified on hardware — and completely invisible. The owner experiences it as a volume knob that has quietly gone sluggish inside sealed furniture. Two surfaces: **(1)** a cross-route fault badge on the **Settings** nav pill, reusing the bell-failure §3.7 pattern verbatim (same corner, same 12 px glyph) — amber `warning` for Degraded, `--signal-red` `error` for a hard fault, amber `link_off` for absent.

**Three glyphs, not one glyph in two colours:** Designer separates the tiers by colour alone, and colour alone fails WCAG 1.4.1 and this project's own §8.3 rule.

**(2) One** Radzen notification, **once per session, on escalation only** — *“Knob settings couldn't be applied. The knobs still work, but they may feel wrong.”* / *“Knob safety settings couldn't be applied. Volume is limited until this is fixed.”* The latch is monotonic and **never resets**, so `Degraded → Configured → Degraded` speaks **once**; ten literal tests prove every row of the table.

**A healthy boot stays completely silent** — no toast, no splash, no banner. Also adds the `ConfigStatusChanged` event and its SignalR broadcast (**the tier only** — the field detail stays on `ENC-8`'s page, which is the same `UI-2` load argument answering a different question), **resets the tier to `Unknown` on disconnect** (today an unplugged device still reports `Configured`, and the same value drives the volume clamp), and finally consumes `ENC-0`'s `WasEverConnected` flag, which nothing has used since it shipped.

⛔ **Adds no markup to the Settings page and no endpoint to `IntegrationsController`** — the punch list attributes the `Sent` vs `Read back` table and its buttons to this row; they are `ENC-8`'s, decided once in the joint planning pass.

**11 tasks, 5 phases, 15-step browser Test Plan.**

---

### PHN-1a — ADR-029 PR 1 — the event-playback contracts.

| Field | Value |
|---|---|
| Status | ✅ |
| Plan | [`design/plans/PHN-1a-event-playback-seam-contracts.md`](../design/plans/PHN-1a-event-playback-seam-contracts.md) |
| Spec / handoff | [ADR-029](../../docs/decisions/2026-08-03-gv-audio-through-engine.md) D1/D2/D4 · [PHN arc PR breakdown](../design/plans/PHN-arc-pr-breakdown.md) PR 1 · [punch list §3.5 `PHN-1`, §2 `O6`](../handoffs/HANDOFF-GA-PUNCH-LIST.md) · [phone/audio handoff](../design-handoffs/HANDOFF-phone-console-audio-and-canned-replies.md) |
| Depends on | [#528](https://github.com/mmackelprang/RTest/pull/528) · **None — was the head of the arc.** `O6` makes it the predecessor of `PHN-2`; PRs 2-7 of the breakdown all sit behind it and are **not yet planned**. |
| Branch | `feat/phn-1a-event-playback` |

**ADR-029 PR 1 — the event-playback contracts.** 🔴 **P0, `O6`, and the head of the seven-PR phone arc.** A new **`IEventPlaybackService` in `Radio.Core`, sitting BESIDE `IAnnouncementService` rather than inside it** — the announcement service is fire-and-forget *by signature* (bare `Task`, no identity, one global `StopAsync`) and has two callers that depend on exactly that; the split it encodes is **attended vs unattended**, which is what PR 4 and PR 5 branch on. Plus the **closed discriminated `EventPlaybackRequest` with asymmetric arms** — speech carries literal text, voicemail carries a `(kind, id, duration)` **reference** — and the `EventPlaybackSnapshot` anchor (position + broadcast time + state; **no position tick**, ADR §8.2). Plus `IEventAudioSource` gaining `Position` / `IsSeekable` / `SeekAsync` / `PauseAsync` / `ResumeAsync`, copied verbatim from `IPrimaryAudioSource` and implemented on `AudioFileEventSource` and `TTSEventSource`.

⚠ **NEVER a caller-supplied URL** — that is an SSRF primitive, and "it's a LAN kiosk" is not a defence. Pinned two ways: `Validate` rejects a URL-bearing `MediaId` with a named reason, and a reflection test asserts the request type declares **no** URL-shaped property at all.

⚠ **PLANNING FOUND THE ADR WRONG ON ITS OWN LOW-RISK CLAIM, and it adds a task.** ADR §8.3 says D4 is "a lift" because `FilePlayerAudioSource` "already implements seeking through `SoundFlowPlaybackService`".

**`SoundFlowPlaybackService` has no seek method at all**, and `FilePlayerAudioSource.SeekCoreAsync` (`:910-922`) assigns `_position = position` and returns — it moves a field, not any audio, under an `IsSeekable => true` at `:119`. That is a **fourth** instance of the `CLAUDE.md` § Pre-Merge Review comment-accuracy class; a **fifth** is `SoundFlowPlaybackService.GetPosition` returning `TimeSpan.Zero` behind the comment *"Position tracking not available in current SoundFlow API"* — false: `ISoundPlayer.Time` exists in the restored SoundFlow 1.4.1, along with `bool Seek(TimeSpan, SeekOrigin)`.

**So PR 1 builds the primitive (Task 4) instead of lifting one; `GetPosition` has zero callers, so the fix carries no blast radius.** `FilePlayerAudioSource` is **NOT** fixed here — live primary path, own UAT, logged to `FUTURE-WORK` instead.

⚠ **Two completion traps the ADR half-missed:** a seek OR a pause makes `AudioFileEventSource`'s wall-clock `Task.Delay(_duration)` (`:205`) fire at the wrong time (ADR §14 Q4 caught only the seek half), and pausing a `TTSEventSource` would make its monitor loop read `!IsPlaying(Id)` as **natural completion** (`:169-175`) — no document mentions this one. Both fixed by re-arming on transport events; **no poll and no timer is added** (ADR §1.3).

⛔ **Do NOT use `POST /api/sources/events/{tts,file}` as a template** — re-verified live at the cited lines: `_duckingService` taken at `:44` and never read, `mixer.AddSource` at `:651` never removed or disposed, `PlayFileEvent` double-plays via `:719` then `:732`. 🎁 **Ships a gift to PR 4:** `DuckingServiceCharacterizationTests` pins that ducking is **binary and transition-only today**, so PR 4's change to it lands as an edited test in PR 4's own diff rather than as a silent shift inside a shared audio service.

---

### OPS-5 — Stale static assets on the kiosk — `Cache-Control` was absent entirely.

| Field | Value |
|---|---|
| Status | ✅ |
| Plan | _no plan — small operational fix, scoped in this row_ |
| Spec / handoff | `CLAUDE.md` § Deployment ("Verifying a deploy actually landed") |
| Depends on | — |
| Branch | `fix/static-asset-cache-control` |

**Stale static assets on the kiosk — `Cache-Control` was absent entirely.** **This is the hole `OPS-1` left in deploy verification, and it silently invalidated any UAT of a styling change.** `Radio.Web`'s `UseStaticFiles()` sent `ETag` and `Last-Modified` but **no `Cache-Control` at all**, so browsers applied heuristic freshness (RFC 9111 §4.2.2) and reused `css/`, `js/`, fonts and the Radzen theme **without revalidating** — the server offered a cheap way to check and never told the client to use it. Measured 2026-09-02 while UAT'ing `ENC-4c`: the kiosk painted a `design-system.css` of 775 rules missing the whole `ENC-4` block, i.e. a copy predating a deploy earlier the same day, and those measurements only became valid after a forced reload.

**A CSS-only change could land, pass the SHA check on both services, and still not be on the panel** — `OPS-1` verifies the git SHA stamped into each *assembly*, a true statement about which binary runs and a silent one about which bytes a browser paints. The kiosk relaunch does not help either: Chrome's HTTP cache lives in the profile directory and outlives the process.

**Fix:** `Cache-Control: no-cache` on everything `UseStaticFiles` serves, via a testable `StaticAssetCaching.CreateOptions()` (7 unit tests). That is *revalidate before reuse*, **not** *don't store* — the existing `ETag` turns it into a `304` with **0 bytes** (measured; vs 193,069 on a full GET).

**Applied uniformly on purpose:** nothing this app links is content-hashed — it is Blazor *Server*, so `_framework/` carries `blazor.web.js` at a fixed path rather than a fingerprinted set, and `_content/Radzen.Blazor/*`, `Radio.Web.styles.css`, `css/*`, `js/*`, `fonts/*` are all stable names (`js/virtual-keyboard.js?v=2` is a *hand-maintained* buster — evidence of someone patching this by hand once). A long `max-age` on any of them is this same bug with a longer fuse; caching hard needs fingerprinting first (`MapStaticAssets` + `@Assets[...]`), a larger change deliberately not taken. `Radio.API` serves no static files and needed nothing. `Deploy-ToLinux.ps1` already deleted the kiosk profile's cache for this reason (since 2026-08-18) — one profile on one box, nothing for a LAN client, nothing under `-NoRestart`; left in place, but no longer what correctness rests on.

**Verified on the appliance:** header present on all 6 asset classes; `If-None-Match` → `304` **carrying the header** (so `OnPrepareResponse` runs on the revalidation path — confirmed, not assumed); and the bug itself closed — a CSS probe reached the kiosk's *computed style* over CDP after a plain `location.reload()` **with no cache clear, no restart and no relaunch**, isolating the header as the sole mechanism.

---

### PHN-1b — ADR-029 PR 2 — `GvMediaClient`, the bounded cache, and API-side auth.

| Field | Value |
|---|---|
| Status | ✅ [#534](https://github.com/mmackelprang/RTest/pull/534) |
| Plan | [`design/plans/PHN-1b-gvmedia-client-cache-and-auth.md`](../design/plans/PHN-1b-gvmedia-client-cache-and-auth.md) |
| Spec / handoff | [ADR-029](../../docs/decisions/2026-08-03-gv-audio-through-engine.md) D3/D8 · [PHN arc PR breakdown](../design/plans/PHN-arc-pr-breakdown.md) PR 2 · [punch list §3.5 `PHN-1`, §2 `O6`](../handoffs/HANDOFF-GA-PUNCH-LIST.md) · [`PHN-1a` plan](../design/plans/PHN-1a-event-playback-seam-contracts.md) §0.4/§5 — **authority over the ADR wherever they disagree** |
| Depends on | **`PHN-1a`** ✅ [#528](https://github.com/mmackelprang/RTest/pull/528) — merged, so this row is claimable now. Blocks PR 3 (`EventPlaybackService` + `POST /api/audio/events`), which consumes `GvMediaClient` and `GvMediaOptions`. `O6` still governs the arc. |
| Branch | ✅ [#534](https://github.com/mmackelprang/RTest/pull/534) — merged |

**ADR-029 PR 2 — `GvMediaClient`, the bounded cache, and API-side auth.** 🔴 **P0, `O6`, second of the seven-PR phone arc.** A typed `GvMediaClient` in `Radio.Infrastructure/External/` that fetches a voicemail recording **server-side** into a size-bounded LRU disk cache at `./data/gvmedia/`, a `GvMediaAuthHandler` that can carry `X-RotaryPhone-Auth` where a browser `<audio>` element never could, and Radio.API's own `GvMedia` config block.

**No endpoint, no `EventPlaybackService`, nothing that plays a sound** — PR 3 is the first PR a user can reach.

⚠ **The cache is the load-bearing part and must not be reviewed as an optimisation.** GV auth is dead ~9 minutes in every 20 (`XR-3`) and their `/api/gvbridge/status` reports healthy *during* the blackout, so a replay 30 s later has ~45% odds of 502ing without it. Its correctness properties are: a hit never touches the network, eviction **actually deletes**, and `CacheMaxMegabytes = 0` is a **no-cache** path rather than an infinitely-evicting one (ADR ⟨A1·2⟩).

⚠ **PLANNING FOUND THE ADR WRONG ON THE CLAIM THAT SET THIS ROW'S RISK.** ADR §5.1/§10.1 say Radio.API has *"no `AddHttpClient`, no `IHttpClientFactory`, and no `DelegatingHandler` infrastructure at all"* and the breakdown concludes the handler infrastructure is *"genuinely net-new"*. The grep is right about the **directory** and wrong about the **container**: `Program.cs:102` → `AddSoundFlowAudio` → `AudioServiceExtensions.cs:257` `AddPhoneIntegration` (unconditional) → `:469` `AddHttpClient<PhoneContactLookupService>()`, and `Program.cs:107` → `AddRadioWeather` → two more named clients. `IHttpClientFactory` resolves in Radio.API **today**, and `Microsoft.Extensions.Http` is already a package reference. Genuinely net-new is only the handler **type**, which has a 31-line template plus tests in `Radio.Web`.

⚠ **ADR §5's registration instruction walks into the DI hazard this row exists to close** — *"beside its sibling in `AudioServiceExtensions.cs`"*, but that sibling lives inside `AddPhoneIntegration`, reachable only through `AddSoundFlowAudio`, so registering there buries the feature in the audio graph and any test resolving it initialises real audio hardware. That is exactly why `ActiveSourceAccessorRegistrationTests` can only inspect descriptors, and therefore exactly why **nothing in this repo would catch a missing registration today** — `ValidateOnBuild`/`ValidateScopes` appear **nowhere** in `src/` or `tests/`.

**Scoping correction:** a standalone `AddGvMedia` following the `AddRadioWeather` precedent, which is what makes this row's **first real build-and-resolve guard** possible.

⚠ **ADR §5.1 tells this row to copy `PhoneContactLookupService`'s masking, and that file leaks on four lines against one** — raw number at `:62` (Information, **with the contact's full name**), `:78`, `:96-97`, and `:102` (Warning, so it still reaches the journal after `LOG-11`); the one masked line still logs `contact.Name` in full.

**A fifth leak nobody had named: exception messages**, which every caller's catch logs. Rule here is *no raw id in a log message, a log argument, or an exception message*, masked as a **hash prefix** (`gvm:1a2b3c4d`) rather than `***last4` — nobody recognises a voicemail id, so a suffix leaks characters for zero operator benefit — pinned by a test that captures every line at every level across success/404/502/timeout/cache-hit. ⚠ **Four decisions PR 1 handed forward are settled here, so they cannot drift again:** `MaxSpeechChars` is **rejection, not truncation** (ADR §4.2 overridden — its own rule is that utterance composition belongs to `Radio.Web`, and a server that speaks less than it was asked while returning 200 is the untruth PR 1 refused when it made `SeekAsync` throw); `IEventAudioSource.SeekAsync` **stays `Task`** (widening breaks D4's verbatim-lift and drags in `FilePlayerAudioSource`, a live primary path — a refused seek is still visible as an anchor that does not move); `Label` gets `MaxLabelChars = 128` in `Validate`, **implemented by PR 3** because it would be unreachable here; and the masking rule above. ⛔ **Do NOT use `POST /api/sources/events/{tts,file}` as a template** — re-verified live at `c830fb8`: `_duckingService` taken at `:44`, never read; `mixer.AddSource` at `:651` never removed or disposed; `PlayFileEvent` double-plays via `:719` then `:732`. ⛔ **Do not touch `DuckingServiceCharacterizationTests`** — PR 4's tripwire, all four green. ⚠ **Deploy trap the ADR's D8 table depends on and does not mention:** `src/Radio.API/appsettings.Production.json` **does not exist**, the per-machine file ships from `deploy/<target>/`, and `Deploy-ToLinux.ps1:217` excludes it from rsync while `:222` seeds it **only when absent** — so a repo edit to it will **not** reach a box that already has one. Defaults therefore go in `src/Radio.API/appsettings.json` (which *is* overwritten), and flipping `AuthKey` on a live box is a documented hand edit plus a restart.

---

### ENC-6 — Sleep, wake, and the three-state model — the non-blanking half.

| Field | Value |
|---|---|
| Status | ✅ |
| Plan | [`ENC-6-sleep-wake-state-model.md`](../design/plans/ENC-6-sleep-wake-state-model.md) — 10 tasks |
| Spec / handoff | [punch list §3.5 `ENC-6`](../handoffs/HANDOFF-GA-PUNCH-LIST.md) · [encoder handoff **Rev 5** §8](../design-handoffs/HANDOFF-rotary-encoder-mapping.md) · [`ENC-15` gate report](../uat/2026-09-02-enc15-touch-wake-gate/REPORT.md) — **withdraws the blanking half** |
| Depends on | **✅ met** — `ENC-1` [#498](https://github.com/mmackelprang/RTest/pull/498) and `ENC-4` [#519](https://github.com/mmackelprang/RTest/pull/519) / `ENC-4c` [#526](https://github.com/mmackelprang/RTest/pull/526) all merged. **`ENC-15` was the hard predecessor of the blanking half only, and that half is out of scope.** Not blocked by `ENC-5`/`ENC-7` in either order, but **shares `RotaryEncoderActionRouter.cs` with both** — expect to rebase. |
| Branch | `feat/enc-6-sleep-wake` |

**Sleep, wake, and the three-state model — the non-blanking half.** 🔴 **P0, the last unplanned one, and the row that closes the overnight failure mode.**

⚠ **THE BLANKING HALF IS WITHDRAWN AND MUST NOT BE REINSTATED.** `ENC-15` was its hard predecessor and **its gate FAILED** on 2026-09-02 ([report](../uat/2026-09-02-enc15-touch-wake-gate/REPORT.md)): the touchscreen is powered by the panel and **leaves the USB bus when it blanks**, so touch cannot wake it — there is no device left to generate the event — and `cafe:4005` has **zero evdev nodes**, so a knob cannot wake the compositor either. That is one *application-mediated* wake path where two were required, and the investigation **reproduced the brick** (a ~13 s on/off oscillation the documented recovery line could not break).

**So this row builds NO DPMS, no `Ambient-Dark`, no `Standby-Dark`, no re-blank timers and no encoder-presence coupling rules.** Designer Rev 5 §8.5 and §15's first and last *Sleep, wake, blanking* checkboxes are out of scope. If a later session reads “ENC-6” and reaches for blanking, `design/INTEGRATIONS.md` §1 and `design/FUTURE-WORK.md` §7 (Sleep Mode) both carry the reason it stays off.



**What ships — and the five-state model does still cohere as three.** Rule 1 (“if the panel is dark the first input lights it”) governed *only* the two dark states, so it drops out whole; Rule 2 governs all three survivors and §8.3 already specifies both remaining columns completely.

**(1) The headline defect, and it is current behaviour:** idle-at-30-min navigates to `/sleep` **without calling `SleepService`**, so `IsSleeping` stays `false` and the API never learns the clock is up. Fixed by **`Sleep.razor` reporting itself** through a new `POST /api/system/sleep-screen` — which also collapses the finding a Builder confirmed today while shipping `ENC-4`, that **`/sleep` reached by idle and `/sleep` reached by the Sleep pill are different states**.

⚠ **Do NOT “fix” this by making `idle-dimmer.js` call `SetSleepAsync(true)`** — Ambient is *defined* by audio still playing, so that converts it into Standby.

**(2) The wake latch.** `TryWakeFromSleep` calls `WakeAsync` fire-and-forget and returns `true`, so a 10 ms poll discards every following event; a synchronous `TryClaimWake()` makes the state read `Awake` from the claim instant. Under the new model the window is **worse** than the handoff assumed — leaving Ambient needs a *browser round trip*, not just an await. *A fast spin must lose one detent, not twelve.*

**(3) D22, settled scope, not an open question:** from Standby a **turn** lights nothing new and **does not resume audio**; a **press** (any button) or a **screen tap** does. Owner approved Designer's narrowing verbatim — *“that D8 narrowing is fine, keep it.”* **(4) Rule 2:** VOLUME **acts in place** on the lit clock and does not change screens; everything else wakes to the full UI and is consumed.

**(5) The refinement that turns a loss into an answer:** a consumed input still renders that knob's **current value** — *the first detent tells you where you are, the second one moves it* — which is also what stops three knobs looking broken for a whole standby, since D22 makes every turn there consumed. Plus the Standby hint, closing the `TODO(ENC-6)` `Sleep.razor:113-116` has carried since `ENC-4`.



⚠ **Three things a reviewer should check rather than assume.** **(a)** This row **does not depend on `ENC-5`/`ENC-7` and is not blocked by them, in either order** — the gate runs *before* the dispatch tables and the only index it compares is `0`, which is VOLUME under both mappings (already pinned by `EncoderIndexZero_IsVolume_UnderBothTheOldAndTheNewPhysicalOrder`); the consumed-value readout is a **fourth parallel array beside the two `ENC-5` Task 7 already reorders**, index threaded in so no literal is left behind. If `ENC-5` lands first, re-read the router — its handlers gain a leading `int index` and **the code wins**.

**(b)** Two shipped assertions **invert and must be updated, not deleted**: `WakeConsumesThePressEdge_…`'s `Assert.Empty(h.Hud.Published)` (a consumed input now publishes, by design) and `SleepService`'s class doc, which claims DPMS control the code has never performed — a **fourth** comment/code mismatch of the class `CLAUDE.md`'s pre-merge rule exists for.

**(c)** `dotnet test` **cannot** cover the new HTTP round trip: `AddHermeticTestRig` fails every outbound call by design, so a null result is the *expected* state — exactly how `ENC-8` shipped a page that could not deserialize its own response with a green suite.

**UAT scenario B is the only gate on it, and the plan's Test Plan exercises both `/sleep` entry paths separately** because a run through the pill produces a false pass for the idle path.



📋 **PLANNED 2026-09-02** — [`design/plans/ENC-6-sleep-wake-state-model.md`](../design/plans/ENC-6-sleep-wake-state-model.md), **10 tasks** across 4 phases, **2 declared deviations** (§0.4) and **3 mechanism decisions** the handoff does not make (§0.3).



✅ **SHIPPED 2026-09-02** — [#539](https://github.com/mmackelprang/RTest/pull/539). Three states derived from `IsSleeping` + a new `IsSleepScreenVisible` the `/sleep` page reports about itself; the sleep gate, the `TryClaimWake()` latch, D22, the consumed-value readout and the Standby hint all landed.

**Blanking did not ship and must not be reinstated.** ⚠ **Three things the plan got wrong, all verified against the tree:** (1) its `_currentValuePublishers` literal was the **pre-`ENC-5`** order and would have put a TUNING readout on the SOURCE band — *the exact defect its own four-array test exists to catch* — and (2) **that test would not have caught it**, because it asserted only `card.EncoderIndex`, which every publisher threads through from its own parameter; it now pins the label per index. (3) `SystemControllerTests` is an HTTP integration class, so the plan's controller-construction helpers do not exist; Task 3's facts were rewritten over real HTTP and assert the **raw wire text** `"wakeState":"Ambient"`, which catches the enum-as-number regression a typed read would accept.

**Also: "0 warnings" was never true here** — `main` carries 53 pre-existing `IDE0011`; the set is byte-identical before and after.

⚠ **Open follow-up, recorded in `design/FUTURE-WORK.md` §7 rather than fixed:** `IsSleepScreenVisible` is in-memory, so an API restart while the kiosk is parked on `/sleep` reinstates this row's headline defect until something re-renders — and every deploy restarts `radio-api`. `SetSleepScreenVisible` was made **edge-triggered** here so the re-report heartbeat that closes it cannot wipe an in-flight wake claim.

---

### TEST-4 — The BT capture watchdog's flaky test — a wall-clock test window racing an independent wall-clock poll loop.

| Field | Value |
|---|---|
| Status | ✅ |
| Plan | — _(Builder-discovered; no Planner spec — the diagnosis is in this row and in the test file's class-level `<remarks>`)_ |
| Spec / handoff | `CLAUDE.md` → **Test Timing** · `tests/Radio.Infrastructure.Tests/Audio/Services/BluetoothCaptureWatchdogTests.cs` `<remarks>` |
| Depends on | — _(no dependency; test-only, touches no production file)_ |
| Branch | `fix/flaky-bt-capture-watchdog-test` |

**The BT capture watchdog's flaky test — a wall-clock test window racing an independent wall-clock poll loop.** `BluetoothCaptureWatchdogTests.IntermittentStall_ResetsCounter` failed `Build and Test` on `main` at `2a81f56` and passed on `c3b62d8` with no change to the file: timing-sensitive, not a regression.

⚠ **"It passed on the retry" was not the resolution** — per `TEST-1`/`TEST-3` and criterion (d), a randomly-red suite trains everyone to re-run rather than read, and five Builders were merging into `main` the day it surfaced.

**The root cause is entirely in the test; the production watchdog is correct** and was not changed — which matters, because `AUD-8`'s watchdog guards a real long-uptime capture failure and this repo has a documented long-running capture-lifecycle bug. The test sequenced three phases with `await Task.Delay(60)` while `BluetoothCaptureWatchdog` polled the snapshot source on its own independent `Task.Delay(20)` tick, **with no rendezvous between the two clocks**. Nothing guaranteed the watchdog ever observed the middle, below-threshold phase — the one whose entire job is to reset `_consecutiveStalledChecks`.

**Reproduced at 13/200 under 64 concurrent CPU burners on a 32-core host**, and the poll log names the mechanism exactly: the whole phase-2 window (`t=60ms → t=125ms`) elapsed **without a single poll** — ticks stretched to 42–91 ms, the reset value was set and replaced unobserved, and phase 1's two stalled polls concatenated with phase 3's three into the five consecutive checks that then **correctly** fired. Given the polls it actually received, raising was the right behaviour.

**Fixed test-only.** The fake `ICaptureStreamSnapshotSource` is now a **rendezvous gate**: the watchdog parks on entry to every `GetCaptureStreamSnapshot()` until the test grants that poll, so a test states how many polls observe each value and every assertion runs while the watchdog is frozen before its next read. Polls are counted, not timed; `WatchdogTickIntervalMs` now affects only how fast the tests run, never whether they pass.

**Verified 200/200 at the same 64-burner load that produced the 13/200 failure rate** — the apples-to-apples comparison — plus 200/200 and 360/360 (all six tests) at 40 burners: **760 executions under load, zero failures**, against load severe enough to slow each iteration ~12x.

⚠ **No box UAT is owed and none was run** — this is test infrastructure with no user-visible surface; `build.yml` is the gate.

**Sibling tests:** three shared the shape but only in the *safe* direction (starvation could only remove polls, never flip an assertion red); they are now exact rather than "at least" assertions.

**Two further defects found and fixed while there.** (1) `NullSnapshotSource_ExitsImmediatelyWithoutRaising` documented that it *"verifies the watchdog idles (never enters its main loop)"* while asserting only `ConsecutiveStalledChecksForTest == 0` — which **reads 0 on both paths**, because a null snapshot resets the counter every tick. The doc claimed a verification the assertion did not perform: a sixth instance of the `CLAUDE.md` comment-overclaim class. It now asserts `ExecuteTask` reaches `RanToCompletion`, which is what actually distinguishes the early return from the loop. (2) `AboveThreshold_RaisesAfterConsecutiveChecks` asserted `RaiseCount >= 1`; it now pins the exact count, the one-short boundary, and the post-fire reset.

**The pattern is recorded in `CLAUDE.md` → "Test Timing — never race a wall clock against a wall clock"**, because it is not a one-off: the same shape is live in `Radio.Web.Tests` (see the `NowPlayingPanel` fast-follow below).

---

### PHN-5 — WIDENED BY OWNER DECISION 2026-09-05, AND PLANNED — read this before the original text below, which describes the four-site version.

| Field | Value |
|---|---|
| Status | ✅ [#580](https://github.com/mmackelprang/RTest/pull/580) |
| Plan | [`PHN-5-phone-pii-out-of-the-logs.md`](../design/plans/PHN-5-phone-pii-out-of-the-logs.md) |
| Spec / handoff | [ADR-029](../../docs/decisions/2026-08-03-gv-audio-through-engine.md) §5.1 (the citation that propagates it) · [`PHN-1b` plan](../design/plans/PHN-1b-gvmedia-client-cache-and-auth.md) §0.3 ⓸ (the count, and the masking rule that replaced it) · `design/FUTURE-WORK.md` |
| Depends on | **None.** Independent of the ADR-029 arc — `PHN-1b` only *found* it. Best done before `PhoneIntegration:Enabled` is ever flipped. |
| Branch | `fix/phn-5-phone-pii-out-of-the-logs` |

⭐ **WIDENED BY OWNER DECISION 2026-09-05, AND PLANNED — read this before the original text below, which describes the four-site version.** The owner ruled the row covers **every site that logs a phone number or a real contact name**, not just `PhoneContactLookupService`. That is **eleven sites across six files and three assemblies** — the owner's list of ten, plus `src/Radio.API/Services/PhoneCallIntegrationService.cs:127`, which logs `$"Incoming call from {callerName}"` at Information where `callerName` **falls back to the raw number**, and whose *identical string* is masked nine lines later by the callee (`AnnouncementService.cs:97-98`).

⚠⚠ **TWO OF THE ROW'S STATED PREMISES DID NOT SURVIVE VERIFICATION, and both make the row WORSE than filed.**

**(1) `LOG-11`'s “the journal carries Warning and above” is true of `Radio.API` ONLY.** The API adds its console sink in code with `restrictedToMinimumLevel: Warning` (`Radio.API/Program.cs:48-53`); **`Radio.Web`'s console sink has no restriction at all** and its `MinimumLevel.Default` is `Information` — so under systemd every `Radio.Web` Information line reaches `journalctl -u radio-web`.

**(2) The row's “latent until `PhoneIntegration:Enabled` flips” is FALSE for the five `Radio.Web` sites:** that service **never binds `PhoneIntegration` at all**, and `PhoneHubService.StartAsync()` is called unconditionally at `Radio.Web/Program.cs:652-653`.

**So `PhoneHubService.cs:82` — a raw phone number at Information — is written to journald on every incoming call, on a stock box, today**, and `GvTrunkApiService.cs:94` (Error) with it. The row is live, not latent.

⭐ **The fix reuses `LogSafeText` rather than minting a second idiom** — one new method, `ForPhone` → `phn:{8 hex}` over the **normalised** number (hashing the raw string would give one caller three tokens and destroy the correlation the mask exists to buy), and **contact names are DELETED rather than tokenised**, per `LogSafeText`'s own rule that where enumeration is the threat you log nothing.

⚠ **This REVERSES `TTS-11` §6.1's stated expectation** that these sites would keep the local `***{last4}` idiom; plan §1.2 argues it and §7.3 names what would falsify it — it is the one decision in the row worth the owner's eye. ⭐ **The durable deliverable is the lint rule:** `LogSafetyLintTests.cs:62-67` deliberately does **not** enforce `phoneNumber` because *“a rule over it would be all exemption and no coverage”* — this row removes the exemptions and turns the rule on. ⚠ **Two defects found in that same test file and fixed here:** its `SafeCall` regex does not match `ForPhone`, so the rule would flag every FIXED site; and **`LogSafetyLintTests` FAILS in any checkout whose path contains a `worktrees` segment** — **measured**, not reasoned, and unrelated to PII (plan `C-100`, §6.5 offers it as a separate row if preferred). ⛔ **Deliberately NOT fixed, and filed instead:** the `PhoneIntegration:Enabled` asymmetry (verified — **exactly one reader in all of `src/`**, `PhoneCallIntegrationService.cs:44`) and `IntegrationsController.cs:215-223` reporting `Enabled = true` unconditionally. Both are behavioural changes and belong to the owner (plan §6.1). **Est. 1 d**, as scoped. ⬇ **THE ORIGINAL ROW TEXT FOLLOWS, unedited:** **`PhoneContactLookupService` logs raw phone numbers on four lines and the contact's real name on the one line it calls masked.** ⚠ **This is a PII-in-logs defect, not a style issue** — filed by `PHN-1b` rather than fixed there, because it is a different subsystem with its own callers and deserves its own reviewable change. Verified against the tree, `src/Radio.Infrastructure/External/PhoneContactLookupService.cs`: **`:62`** `LogInformation("PBAP contact found: {Number} → {Name}", phoneNumber, contact.DisplayName)` — raw number **and the contact's real name**, at **Information**, which since `LOG-11` persists to the file sink at `/opt/radio-console/logs/radio-*.txt`; **`:78`** `LogDebug("Looking up contact for {PhoneNumber}", phoneNumber)` — raw; **`:96-97`** `LogDebug("Contact lookup returned {StatusCode} for {PhoneNumber}", …, phoneNumber)` — raw; **`:102`** `LogWarning(ex, "Contact lookup failed for {PhoneNumber}", phoneNumber)` — raw, at **Warning**, so it is one of the few that still reaches `journalctl` after `LOG-11`, **and it logs `ex`**, so any exception whose `Message` carries the number leaks a second way. The single line the file treats as masked, **`:90`**, masks the number to `***1234` but still logs **`contact.Name` in full** — and ADR-029 §5.1 asks for *"voicemail ids **and caller identity**"* to be masked. So the count is **four raw-number sites against one masked, and the masked one leaks the name anyway.**

⚠ **ADR-029 §5.1 cites this exact file as the masking *example* to copy**, which is how the pattern propagates; `PHN-1b` refused the citation and masked as a hash prefix on every line instead, pinned by a test.

**Exposure, stated honestly rather than inflated:** the only caller of `FindCallerNameAsync` is `Radio.API/Services/PhoneCallIntegrationService.cs:121`, whose `ExecuteAsync` returns at `:44` when `PhoneIntegration:Enabled` is false — and it is false and has never been true. So this is **latent today and becomes live the moment that flag flips**, which is a one-line config change with no code review between it and the leak.

⚠ **A second, smaller instance for the same Planner pass to scope in:** `src/Radio.Web/Services/ContactResolutionService.cs:173` logs a raw number at **Debug** and is **not gated at all** — it is injected into `PhoneMessagesPanel.razor`, the live `/phone` texts surface. Debug is normally below the configured minimum level, so it likely does not emit today; that is a level away from leaking, not a design that prevents it.

**Fix shape (~15 lines):** compute the masked form once at method entry and use only it; mask `contact.Name`/`DisplayName` the same way; do not pass `ex` where its message can carry the number.

---

### PHN-1c — ADR-029 PR 3 — `EventPlaybackService` and the `/api/audio/events` route family.

| Field | Value |
|---|---|
| Status | ✅ [#556](https://github.com/mmackelprang/RTest/pull/556) |
| Plan | [`design/plans/PHN-1c-event-playback-service-and-route.md`](../design/plans/PHN-1c-event-playback-service-and-route.md) |
| Spec / handoff | [ADR-029](../../docs/decisions/2026-08-03-gv-audio-through-engine.md) D1/D2/D3 + §14 Q10 · [PHN arc PR breakdown](../design/plans/PHN-arc-pr-breakdown.md) PR 3 · [punch list §3.5 `PHN-1`, §2 `O6`](../handoffs/HANDOFF-GA-PUNCH-LIST.md) · [`PHN-1a` plan](../design/plans/PHN-1a-event-playback-seam-contracts.md) §0.4/§5 and [`PHN-1b` plan](../design/plans/PHN-1b-gvmedia-client-cache-and-auth.md) §0.3/§0.4/§5 — **authority over the ADR wherever they disagree; this plan's §0.4 C-21…C-33 is authority over both wherever it contradicts them, and it does in three places** |
| Depends on | **`PHN-1a`** ✅ [#528](https://github.com/mmackelprang/RTest/pull/528) and **`PHN-1b`** ✅ [#534](https://github.com/mmackelprang/RTest/pull/534) — both merged, so this row is claimable now. Blocks PR 4 (priority becomes load-bearing), PR 5 (server-owned state + the three stop conditions) and PR 6 (`PHN-2`, retire the `<audio>` element). `O6` still governs the arc. |
| Branch | `feat/phn-1c-event-playback-service` |

**ADR-029 PR 3 — `EventPlaybackService` and the `/api/audio/events` route family.**

🔴 **P0, `O6`, third of the seven-PR phone arc, and the first PR a user can reach.** Implements `IEventPlaybackService`: one in-flight attended playback, a server-minted `playbackId`, a lifecycle that ends exactly once, and ADR §3.3's six routes. Both arms land here — `RemoteMedia` fetches through `GvMediaClient` into the bounded cache and plays the local file as an ordinary file event; `Speech` synthesises through `ITTSFactory` with the engine resolved explicitly.

**No `Radio.Web` change, no `/hubs/audio` broadcast, no ducking change, no config key.**

⚠ **THE SHAPE IS `202` + BACKGROUND ACQUISITION, AND FOUR DECISIONS FOLLOW FROM IT.** PR 1's shipped `StartAsync` doc says it returns at `Preparing` and ADR §3.3 says `202`, so acquisition outlives the response: (1) the acquisition token **must not** be `HttpContext.RequestAborted`; (2) a fetch failure is a `FailureReason` on a `Failed` snapshot, not a status code; (3) `Preparing` must be bounded; (4) no exception may escape the background task.

⚠ **`GvMediaCache.WriteAsync`'s remark says PR 3 passes `HttpContext.RequestAborted`. It must not, and the remark is corrected in this PR (Task 11).** `RequestAborted` is request-scoped on a pooled, reset context — binding acquisition to it would cancel **every** fetch the instant it was accepted, so the RemoteMedia arm would fail 100% of the time looking like a network fault. PR 2's staging fix is still right and still load-bearing; only its stated *trigger* was wrong. The cancellation that actually exists is `StopAsync`, a replacing `StartAsync`, and disposal — all three land mid-`WriteAsync`.

⚠ **PLANNING SETTLED PR 2'S DEFERRED GVBRIDGE QUESTION BY READING THEIR SOURCE, AND FOUND A BUG THAT INVERTS A HANDOFF INSTRUCTION.** `D:\prj\RotaryPhone\...\GvVoicemailController.cs`: the audio route is `PhysicalFileResult("audio/mpeg")` with `Content-Length` present on the whole-body GET this client issues, and answers `200`/`404`/`502`, plus `401` once `GvBridgeAuthMiddleware`'s default-off gate is configured — so PR 2's size bound and auth handler are both correct.

**But `GetAudio` resolves through `FindNodeAsync`, which never checks `ListVoicemailsAsync`'s `Succeeded` flag** — unlike the sibling `GetList`, which guards it and returns 502 with a comment saying why. A failed authenticated list returns an **empty** item set, so `FirstOrDefault` yields null and **the route answers `404 "has no recording"` during a GV auth blackout** — ~9 minutes in every 20. Both handoffs say map `NotFound` → 404 *"retrying will not help"*, and `IsPermanent` says the same: **wrong ~45% of the time**, telling a user a voicemail is permanently gone when it will play in a minute. That is the `GV-6`/`GV-8` class arriving through an unwatched door.

**Fix: `IsPermanent` becomes `Disabled`-only** (Task 10), the name `MediaNotFound` survives so nothing is collapsed, and the cross-repo ask is written out for the owner rather than filed here.

⚠ **`TTSOptions.GenerationTimeoutSeconds` has never had a reader** — declaration, a Web DTO twin and a `RadzenNumeric` the owner can set, and nothing in `src/Radio.Infrastructure`. So synthesis is unbounded and a hang would park the seam in `Preparing` forever; PR 3 gives the knob its first reader by bounding its own acquisition, without touching `TTSFactory`.

⚠ **The `TTSParameters` trap was four fields wide when this row was written; `TTS-9` closed two of them, and it is now TWO.** `Engine` and `Voice` are nullable as of [#548](https://github.com/mmackelprang/RTest/pull/548) and fall back to configuration correctly; `Speed` and `Pitch` are still non-nullable with `1.0f` initializers, so any non-null `TTSParameters` silently pins them to the type's default rather than to `TTS:DefaultSpeed` / `DefaultPitch`. All four are filled explicitly anyway — passing `null` would be correct only until a `VoiceId` is set, which is the trap re-armed.

⚠ **The pin only has teeth because its fixture configures NON-default speed and pitch:** the shipped `1.0f` defaults are identical to the type's own initializers, so the plan's original fixture would have passed against the exact bug it exists to catch.

⚠ **CORRECTED 2026-09-04 by the `PHN-1c` Builder cycle — the security item this row carried is DISCHARGED, and the instruction it gave is withdrawn.** This row previously said `TTSFactory.GenerateESpeakAsync` interpolates the caller's voice into a process argument line, that `espeak-ng -w <path>` is an arbitrary file write, and that PR 3 should **file the live one in `design/FUTURE-WORK.md`**.

**All of that predates `TTS-9`** ([#548](https://github.com/mmackelprang/RTest/pull/548)), which removed eSpeak entirely: `GenerateESpeakAsync` no longer exists, and punch-list `SEC-4` is ✅ closed.

**Nothing was filed and nothing should be** — filing a hole that does not exist is how a future session spends a cycle looking for it.

⚠ **The `VoiceId` allow-list still shipped, on different and still-valid grounds:** it bounds this seam's own new caller-supplied string to `[A-Za-z0-9._~+-]`, 64 chars, which is a strict subset of any known-voice set, so it pre-empts nothing. The surviving **class** question — allow-listing against the engines' known voices — is punch-list **`SEC-5`** and belongs to Planner.

⚠ **The `TTSParameters` trap is TWO fields wide, not four:** `TTS-9` made `Engine` and `Voice` nullable, so only `Speed` and `Pitch` still pin to the type's `1.0f` initializers. Recorded in `design/FUTURE-WORK.md` § *TTS seam* item 1.

⚠ **A stop after natural completion raises `PlaybackCompleted` TWICE** — both sources raise from their monitor *and* from `StopCoreAsync`, and `AudioSourceBase.StopAsync` short-circuits only on `Created`/`Disposed`. `AnnouncementService` is immune by accident (`TrySetResult`); a state machine is not, so terminal transition is once-only via `Interlocked`.

⚠ **`AudioFileEventSourceFactory.CreateFromFileAsync` cannot be used for a cached recording** — it re-roots relative paths against `FilePlayer:RootDirectory` (`/mnt/nas/music` on the box) and estimates the duration ADR §4.1 says to pass through. One new overload; that is also what keeps `SoundFlowPlaybackService` out of the service's constructor and makes the DI guard buildable.

⚠ **`ADR §14 Q10` answered: the speech pre-flight is DROPPED**, synthesis is the only gate — on the deployed config an unsubstituted `${secret:` tag advertises Google as *available* anyway, so the pre-flight would miss the actual misconfiguration while blocking a fixed engine until restart.

⚠ **A `Speech` snapshot's position is always zero** (`TTSEventSource` never overrides `Position`) — pinned as-is, not faked, handed to PR 5.

⛔ **Do NOT use `POST /api/sources/events/{tts,file}` as a template** — all three defects still live at `d1226da`.

**`AnnouncementService` is the template, and the one line not to copy is that it awaits playback inside the call.**

⛔ **No `mixer.AddSource`** — it does not route audio, and never removing it is where `SourcesController` leaks.

⛔ **Do not touch `DuckingServiceCharacterizationTests`** (PR 4's tripwire) or `INTEGRATIONS.md:566` (still true today; PR 4 makes it false).

**Verification that can actually fail:** a `CustomWebApplicationFactory` test that turns `GvMedia:Enabled` on, points `BaseUrl` at `127.0.0.1:1`, and asserts the playback reaches `Failed`/`MediaTransport` through `GET /current` — route → validate → 202 → background fetch → auth handler → taxonomy → snapshot, end to end, with no network and no GV clock. It also closes PR 2's carried *"does `radio-api` still start"*.

**`./data/gvmedia` writability is RE-CARRIED to PR 6**, not claimed: `GvMedia:Enabled` ships `false` and PR 3 does not flip it, so the first real fetch is still PR 6's.

---

### TTS-9 — Deprecate and remove eSpeak entirely.

| Field | Value |
|---|---|
| Status | ✅ [#548](https://github.com/mmackelprang/RTest/pull/548) |
| Plan | plan-as-handoff (owner brief) |
| Spec / handoff | [`SEC-4`](../handoffs/HANDOFF-GA-PUNCH-LIST.md) · [`TTS-3`/`TTS-7`](../handoffs/HANDOFF-GA-PUNCH-LIST.md) |
| Depends on | — |
| Branch | `feat/tts-9-remove-espeak` |

**Deprecate and remove eSpeak entirely.** Owner-approved 2026-09-03 **over** remediating `SEC-4`, because removal is comparable effort and closes three rows instead of guarding one. Deletes `GenerateESpeakAsync` (the `$"-v {voice} ..."` interpolation that is `SEC-4`), `GetESpeakVoicesAsync`, `IsESpeakAvailable`, the `TTSEngine.ESpeak` enum member, `TTSOptions.ESpeakPath`, and every ESpeak default.

**Closes `SEC-4` by deleting the vulnerable path, closes `TTS-7` (nothing left to install), and removes the root of `TTS-3`.** `O11` is thereby **discharged, not deleted.**

⚠ Accepted trade-off: ESpeak was the only `IsOffline` engine, so there is no TTS at all without network.

---

### ENC-20 — Three knob-feel defects the owner found with his own hand on the panel.

| Field | Value |
|---|---|
| Status | ✅ |
| Plan | _(no plan — owner-reported defects, specified in the dispatch)_ |
| Spec / handoff | [encoder handoff **Rev 8** §5.2 · §5.4 · §7.6 · §15](../design-handoffs/HANDOFF-rotary-encoder-mapping.md) · [punch list `ENC-3`](../handoffs/HANDOFF-GA-PUNCH-LIST.md) |
| Depends on | **✅ met** — `ENC-11` [#509](https://github.com/mmackelprang/RTest/pull/509), `ENC-16`, `ENC-4` [#519](https://github.com/mmackelprang/RTest/pull/519) and `ENC-17` [#553](https://github.com/mmackelprang/RTest/pull/553) all merged |
| Branch | `fix/enc-20-knob-feel` |

**Three knob-feel defects the owner found with his own hand on the panel.** ⭐ **The first findings from real knob use, and the reason they exist is that `ENC-17` proves *mechanism* while *feel* is only reachable by turning the thing.** Shipped as one PR because they are one user-facing complaint ("the knobs don't feel right yet").

**(1) One detent moved volume 4 points; it now moves 1.** VOLUME ran `step_size 2` while the host applied `VolumeStepPercent 2`, so the device's *units* were multiplied into *points* twice over. Now `step_size 1` / `VolumeStepPercent 1`, tiers re-cut `(150ms x2), (80ms x4)`, `VolumeClamp` 6 -> 4. &lt;br&gt;&lt;br&gt;⚠ **And the safety argument's arithmetic was wrong, in the file whose entire job is to justify a safety decision.** `RotaryEncoderConfigDefaults` claimed *"a maximum slew of 6 points per 80 ms"* and *"silence to full takes at least 1.33 seconds"*. The real figures were **12 points** and **0.67 s** — and 0.33 s at the fastest rate tier 2 actually fires at, because **a tier threshold is a maximum interval, not the rate the user turns at**. The claim was not a typo: handoff §5.4's table computes points as `multiplier x 2`, correct only at `step_size 1`, and **`ENC-11` ([#509](https://github.com/mmackelprang/RTest/pull/509)) shipped `step: 2` while inheriting that justification**. Corrected in the code, the handoff (Rev 8), the punch list, `INTEGRATIONS.md` and the harness. &lt;br&gt;&lt;br&gt;**(2) Knobs did not wake the dimmed screen.** `idle-dimmer.js` undims on `pointerdown`/`keydown`/`wheel`/`pointermove`; encoder input is a **SignalR server push and never becomes a DOM event**, so a knob turn neither undimmed nor reset the idle timers. `MainLayout` now wakes on `EncoderHudService.StateChanged`.

⚠ **Not an `ENC-6` regression** — that row shipped the `/sleep` three-state model at the 30-minute boundary; this is the separate 5-minute dim. The input is **not consumed** (unlike ENC-6 Rule 1), and the two stay separate **by construction**: `Sleep.razor` is on `EmptyLayout`, so `MainLayout` is not mounted on `/sleep`. &lt;br&gt;&lt;br&gt;**(3) The change tile vanished too fast.** `HudHoldMs` 1500 -> 2500 — the tail after the hand stops, not the lifetime, since the timer re-arms on every detent. &lt;br&gt;&lt;br&gt;⭐ **`ENC-17`'s first real job, and it paid for itself:** the harness measured **4 points/detent and a 12-point clamp before, 1 and 4 after** — the gap this whole arc was trying to close, measured rather than reasoned about. It also caught that the harness's own `turn()` docstring claimed *"the designed config uses step_size 1"* while VOLUME ran 2, which is **why the harness had under-reported the real knob all along**. &lt;br&gt;&lt;br&gt;📋 **QUEUED 2026-09-03** — owner-reported; specified in the Builder dispatch rather than by a Planner plan. &lt;br&gt;&lt;br&gt;✅ **SHIPPED 2026-09-03** — [#555](https://github.com/mmackelprang/RTest/pull/555). Measured 4 points/detent → 1, clamp 12 points → 4, HUD dwell 2500 ms, and all four knobs wake the dimmed panel.

---

### PHN-1d — ADR-029 PR 4 — priority becomes load-bearing.

| Field | Value |
|---|---|
| Status | ✅ [#558](https://github.com/mmackelprang/RTest/pull/558) |
| Plan | [`design/plans/PHN-1d-ducking-priority-load-bearing.md`](../design/plans/PHN-1d-ducking-priority-load-bearing.md) |
| Spec / handoff | [ADR-029](../../docs/decisions/2026-08-03-gv-audio-through-engine.md) **D5** §6.1/§6.2/§6.3 · [PHN arc PR breakdown](../design/plans/PHN-arc-pr-breakdown.md) PR 4 · [punch list §3.5 `PHN-1`, §2 `O6`](../handoffs/HANDOFF-GA-PUNCH-LIST.md) · [`PHN-1a`](../design/plans/PHN-1a-event-playback-seam-contracts.md) §0.4/§5, [`PHN-1b`](../design/plans/PHN-1b-gvmedia-client-cache-and-auth.md) §0.3/§0.4/§5 and [`PHN-1c`](../design/plans/PHN-1c-event-playback-service-and-route.md) §0.4/§5 — **authority over the ADR wherever they disagree; this plan's §0.4 C-34…C-46 is authority over all of them, and it is in five places — plus **C-46, the owner decision of 2026-09-04 — ✅ now FILED as [`D28`](../handoffs/HANDOFF-GA-PUNCH-LIST.md) in punch list §7 (*Closed 2026-09-04 by the owner*), so this row no longer carries an unfiled action. The plan proposed `D27`; that number was already taken by the `prefers-reduced-motion` decision of 2026-09-02 and the collision was caught before it was written** |
| Depends on | **✅ MET — `PHN-1c` merged 2026-09-04** as [#556](https://github.com/mmackelprang/RTest/pull/556), merge commit `b77ffe12`. **This row is CLAIMABLE NOW, not pending.** The distinction is worth spelling out rather than leaving a reader to infer it from a ✅ further up the table: the plan was written while PR 3 was still in flight, so its own text speaks of the dependency in the present tense — that text is historical, and the dependency is closed. **Builder's first action is still §0.3's re-check list**, which is now possible to run for real: re-grep its twelve assertions against merged `main` and answer them in the PR description. Blocks PR 5 (server-owned state + the three stop conditions) and PR 6 (`PHN-2`, retire the `<audio>` element). `O6` still governs the arc. |
| Branch | `feat/phn-1d-priority-load-bearing` |

**ADR-029 PR 4 — priority becomes load-bearing.** 🔴 **P0, `O6`, fourth of the seven-PR phone arc, and the one to review hardest.** `DuckingService.StartDuckingAsync` starts raising `DuckingStateChanged` for **every source that joins the ducking set**, not only the one that causes the fade; `EventPlaybackService` subscribes and **stops attended playback when a source starts at or above `GvMedia:PreemptAtPriority` (8)** — the key's first reader in its life.

**This is the first load-bearing use of priority in this system**: `GetPriority` has been read in exactly one place, inside `GetActiveEventsByPriority`, which has had zero non-test callers since it was written. This PR gives it its first.

**No `Radio.Web` change, no route change, no broadcast, no duration cap, no config key** — `PreemptAtPriority` already ships in `GvMediaOptions.cs` and in `src/Radio.API/appsettings.json`.

⚠ **FIVE THINGS THAT MAKE THIS SHARP, ALL AUDIBLE RATHER THAN TEST-VISIBLE.** (1) **`GetPriority` answers `DefaultEventPriority` (8) for any event source it has not been told about, and `StopDuckingAsync` deletes what it was told** — so a priority resolved one moment too late reads 8, and every *ending* announcement would stop the voicemail. The handler ignores `IsDucking:false` and reads the priority **synchronously on the raising thread**. (2) **The raise is synchronous and the handler runs inside `AnnouncementService`'s call**, mid-announcement, from `POST /api/notifications/announce` — and `StopAsync` takes a gate `EventPlaybackService` already holds whenever the raise came out of `TearDownAsync`. The stop is **dispatched**, exactly as `OnSourceCompleted` is, for exactly the same reason. (3) ⚠ **The worst outcome available in this PR: a teardown landing between `StartDuckingAsync` and `PlayAsync` produces audio with no `playbackId`** — no route, no chip and no later preemption can address it, so it plays to the end over the announcement that preempted it. The acquisition tail now runs **under `_gate`**, which `TearDownAsync` also holds, making the two mutually exclusive; and a cancelled acquisition **disposes what it acquired**, which PR 3 leaked. (4) **Self-preemption:** `EventPlaybackRequest.Priority` accepts 1-10 and the attended source's own start now raises — so an identity check by reference is what stops a playback posted at `Priority` 8 from stopping itself the instant it starts. (5) ⭐ **OWNER DECISION 2026-09-04 — the mirror direction is deferred, and deliberately.** D5 rule 2 is symmetric: pressing play while a ≥ 8 source is *already* sounding should not add a second voice either. Three options went to the owner; he rejected mixing, **rejected refusing** (*"press play, get an error, nothing happens"* is the punch list's tier (b) shape) and chose **queueing** — wait for the blocker, then play.

**That lands in PR 5, not here**, on his own reasoning turned on the queue: a waiting state nobody can see is the same complaint for longer, and visibility is PR 5's broadcast plus PR 6's chip. Nothing reaches a user in between — `GvMedia:Enabled` is `false` until PR 6 — and what it falls back to is the mixing this system has always done.

**PR 4 pins that behaviour as a characterization test** so PR 5's queue arrives as an edited assertion, exactly as `PHN-1a` did for this row. `ThrowIfAlreadyPreempted`, `PreemptedByPriority` and `EventPlaybackState.Waiting` are **not built here**.

⚠ **PR 5's row must be re-sized**: §5 carries the queue's five open questions, including the awkward one — the wake-up trigger is the `IsDucking:false` raise this PR ignores, and `StopDuckingAsync` raises it only when the ducking set *empties*, so a ≥ 8 source ending while a sub-8 one continues produces no wake.

⚠ **TWO tripwires, not one.** `DuckingServiceCharacterizationTests` is the one all three predecessor handoffs name; `DuckingServiceTests.StartDuckingAsync_MultipleEvents_DoesNotDuckAgain` asserts the same property in a file nobody was told to look at.

**Both are updated, neither deleted.** ⚠ **CITE `design/INTEGRATIONS.md`'s ducking correction BY CONTENT, NEVER BY LINE NUMBER — the number has moved twice in two days, and the most recent *correction* was already wrong on the day it was written.** The claim this PR owns is the struck bullet under **§ How Audio Ducking Works**, beginning *"~~Higher priority announcements can interrupt lower priority ones~~ — **this is not true today.**"* Grep that sentence; do not trust a number.

**The history, recorded so it stops being rediscovered:** three merged plans — [`PHN-1a`](../design/plans/PHN-1a-event-playback-seam-contracts.md), [`PHN-1b`](../design/plans/PHN-1b-gvmedia-client-cache-and-auth.md) and [`PHN-1c`](../design/plans/PHN-1c-event-playback-service-and-route.md) — all instruct the reader *"do not touch `INTEGRATIONS.md:566`"*.

**`:566` has never held this claim and does not hold it today: it is a code fence inside the RotaryPhone hub runbook.** The claim was at `:932` before [#556](https://github.com/mmackelprang/RTest/pull/556); that PR's own banner in this file recorded its new position as `:980`, which is **also wrong** — `:980` is inside a Python request example. It is in fact at **`:997`** at `b77ffe12`, and it will move again the next time anything is inserted above it.

**Three successive documents got this number wrong; that is a citation-format defect, not three typos**, which is why the number is dropped here rather than corrected a fourth time.

**And this PR does not make the struck-through claim true as written.** Announcement-versus-announcement still **mixes** (ADR §6.2 rule 3 declines to fix it); what becomes true is exactly *"an event at ≥ 8 stops attended GV playback"*. Restoring the original sentence would replace a true statement with a false one.

⚠ **`PreemptAtPriority` is safe to LOWER and a trap to RAISE**, and only the lowering case is argued in the ADR: because `GetPriority` answers 8 for every source that never claimed a rank, a threshold of 9 or 10 silently exempts almost everything while leaving the feature apparently intact. A test pins the two shipped defaults against each other; the doc line covers the per-machine override a test cannot see.

⚠ **The live consequence, an acceptance rather than a discovery:** with `PhoneIntegration:Enabled` false, **a doorbell posted to `/api/notifications/announce` at its default priority 8 will stop a voicemail mid-play.** Intended (ADR §6.1).

**Est. 2-3 d, unchanged** — C-46 removed work rather than adding it. **Determinism:** this PR adds no timer, so `TimeProvider` is the wrong seam; what is asynchronous is a `Task.Run`, and the plan adds an internal `PreemptionTail` so the **negative** assertion — *"a priority-5 source changed nothing"* — is a rendezvous rather than a sleep.

⚠ **Plan §0.3 is a re-check list, not decoration.** Nine of its twelve assertions were **verified against real `PHN-1c` code** at `56fef797` rather than against plan text — which is how the plan caught that PR 3 ships `PublishNonTerminal`, not the `Publish` its own plan showed, and that substituting one for the other would reintroduce the synchronous-`PlayAsync`-failure bug its remark describes. Three are still open because Builder was mid-file.

**PR 3 was not merged when this was written** — it has since merged at `b77ffe12`, so its pre-merge review may already have moved some of it: Builder's first action is to re-grep the list against merged `main` and answer it in the PR description.

---

### PHN-1e — ADR-029 PR 5 — server-owned state and the stop conditions that need no client.

| Field | Value |
|---|---|
| Status | ✅ [#561](https://github.com/mmackelprang/RTest/pull/561) |
| Plan | [`design/plans/PHN-1e-server-owned-state-and-the-queue.md`](../design/plans/PHN-1e-server-owned-state-and-the-queue.md) |
| Spec / handoff | [ADR-029](../../docs/decisions/2026-08-03-gv-audio-through-engine.md) **D6, D7**, §8.1, §8.2, §14 Q8 |
| Depends on | ✅ **MET — `PHN-1d` merged 2026-09-04** as [#558](https://github.com/mmackelprang/RTest/pull/558), merge commit `a8656c71`. **This row is CLAIMABLE NOW, not pending** — said in those words rather than left to be inferred from a ✅ one row up, which is the convention `PHN-1d`'s own cell established. |
| Branch | `feat/phn-1e-server-owned-state` |

**ADR-029 PR 5 — server-owned state and the stop conditions that need no client.**

🔴 **P0, `O6`, fifth of the phone arc.** `EventPlaybackService.PlaybackChanged` has been raised on every transition since PR 3 and subscribed by **nothing**; this row connects it to `/hubs/audio` as `EventPlaybackChanged`, caches it in `AudioStateStore`, and seeds that cache once from `GET /api/audio/events/current` so a browser arriving mid-playback is not told the room is silent (ADR §8.1 ⟨A1·4⟩). Plus **the max-duration cap** (D7 §7.1), **entering `/sleep` stops attended playback** (D7 §7.5, closing ADR §14 **Q8**), and **the last-circuit-closed `CircuitHandler`** — the first this application has ever had (D7 §7.3).

**No user-visible change:** `GvMedia:Enabled` is `false` until PR 6, and the chip is PR 6's.

**No config key** — `MaxPlaybackSeconds` already ships. ⚠ **THE QUEUE IS NOT IN THIS ROW — see `PHN-1f`, and read the plan's §0.2 before disputing it.**

⚠ **THREE THINGS THAT MAKE THIS SHARP.** (1) ⭐ **The cap is NOT `CancelAfter` on `Playback`'s token, and two merged plans say it is** (`PHN-1c` §5, `PHN-1d` §5). Nothing observes that token once acquisition returns — the last read is `source.PlayAsync(token)`, which starts playback and returns — so a cap built that way would expire silently at 300 s and change nothing: the worst available shape for something the ADR calls *"THE guarantee"*. It is a one-shot `TimeProvider` timer whose callback **dispatches** a stop (plan C-49). (2) ⭐ **SignalR does not use MVC's `JsonStringEnumConverter`.** `AddControllers().AddJsonOptions` configures the output formatter and nothing else, so handing the snapshot straight to `SendAsync` would put `"state": 1` on the hub while `GET /current` says `"state": "Playing"` — and ADR §8.1 feeds **both** into the same client field. The enums go on the wire as **strings**, which is also what lets a `Radio.Web` build that predates `PHN-1f`'s `Waiting` ignore it instead of failing to parse (plan C-47). (3) **The circuit backstop fires on the TRANSITION to zero, never on an observed zero**, and is registered **singleton** so one instance counts every circuit — a scoped registration gives each circuit its own counter reaching zero on its own close, which is precisely the owner-circuit rule ADR ⟨A1·4⟩ deleted (plan C-52).

⚠ **`AudioStateStore` "had never been constructed in its life" is STALE** — `ENC-12` itself added `MainLayout.razor:20`'s injection, so nothing needs bringing to life (plan C-48).

⚠ **Three things no unit test in this repo can prove** and which the plan's §2.2 settles on the box: that the payload survives the real `JsonHubProtocol`, that the backstop's latency is what ADR §7.3 assumes, and that a **browser refresh does not stop playback**.

⛔ **IT DOES — measured on the box 2026-09-04, twice: reloading the only browser goes 1 → 0 → 1 and stops the playback immediately.** U3 resolved AGAINST the design; see § *Blocker — `PHN-1e`*. The "four minutes late" in the previous wording was a third retention figure, neither the framework's 3 nor this app's configured 10, and the prediction was inverted.

⭐ **RESOLVED — `D30` says the stop is WANTED, so the handler shipped as built and the correction landed on §7.3's reasoning; and the review found a SECOND, independent gap — §7.5's rule never fired on the idle timer, fixed with the `SetSleepScreenVisibleAsync(true)` edge (ADR-029 §16.5).** See § *Resolved — `PHN-1e`'s blocker*. Est.

**3 d**.

---

### PHN-1f — ADR-029 PR 5b — the mirror-case queue (`D28`), and the ducking-args change that makes its wake correct.

| Field | Value |
|---|---|
| Status | ✅ [#564](https://github.com/mmackelprang/RTest/pull/564) |
| Plan | [`design/plans/PHN-1f-the-wait-then-play-queue.md`](../design/plans/PHN-1f-the-wait-then-play-queue.md) |
| Spec / handoff | [ADR-029](../../docs/decisions/2026-08-03-gv-audio-through-engine.md) **D5 §6.2**, `D28` (punch list §7), [`PHN-1d`](../design/plans/PHN-1d-ducking-priority-load-bearing.md) §0.4 C-46 |
| Depends on | ✅ **MET — `PHN-1e` merged 2026-09-04** as [#561](https://github.com/mmackelprang/RTest/pull/561), merge commit `4ec0fb85`. |
| Branch | `feat/phn-1f-mirror-case-queue` |

**ADR-029 PR 5b — the mirror-case queue (`D28`), and the ducking-args change that makes its wake correct.**

🔴 **P0, `O6`, new row: the arc becomes eight PRs.** ✅ **THE 🔒 CLEARED BECAUSE THE PLAN LANDED — that was the row's only lock, and its own flip condition.** This row read *"NOT CLAIMABLE WHEN `PHN-1e` MERGES — THIS ROW HAS NO PLAN"* and *"Flip 🔒 → 📋 only when a plan file exists and this cell links it."* [#563](https://github.com/mmackelprang/RTest/pull/563) wrote that plan on 2026-09-04, the Plan cell now links it, so the condition is met and the row went straight to 🚧. `PHN-1e`'s plan §5 was the **design input**, never the plan — and the planning pass re-derived all five of its settled questions against merged code, where **one did not survive** (C-57, below). Owner decision **`D28`**: pressing play while a source at or above `GvMedia:PreemptAtPriority` is already talking must **wait and then play** — not mix (today), not refuse (rejected as *"press play, get an error, nothing happens"*).

⭐ **The design is `PHN-1e`'s plan §5, complete, with all five of `PHN-1d` §5's open questions settled** — three leans confirmed, one overturned, one dissolved.

**The shape:** a waiting playback **IS** the current playback in a new state; there is no pending slot, so replace semantics, `StopAsync`, `Current`, the re-attach path and the controller's 404/409 rule are all inherited rather than built. Audio is acquired **first** and the wait happens after, so the room's silence is not followed by a fetch — and an acquisition failure surfaces at once rather than after thirty seconds of Waiting.

⚠ **THE OVERTURNED LEAN, AND IT IS THE BULK OF THE ROW.** `PHN-1d` §5 leaned to accepting a known starvation case: `StopDuckingAsync` raises **only when the ducking set empties**, so a ≥ 8 source ending while a sub-8 source continues produces **no wake**, and the playback expires as `Failed`/`WaitExpired` — which is `D28`'s rejected option delivered thirty seconds late.

**Rejected. This row adds `DuckingSourceTransition` and `TriggeringSourcePriority` to `DuckingStateChangedEventArgs`** (a `Radio.Core` change), makes `DuckingService` raise for **every** source that leaves with the true aggregate in `IsDucking`, and updates `AudioManager` to branch on the transition.

⭐ **That closes BOTH residuals `PHN-1d` handed forward as a by-product**: the fade-window race where a synchronous `GetPriority` still answers 8, and the `ActiveEventCount` guard's acknowledged hole — the guard is **deleted**, not supplemented.

⚠ **HIGH RISK, `PHN-1d`'s review posture.** Two hazards make the naive versions wrong: raising `IsDucking:false` while others remain makes `AudioManager` restore the radio to **full volume mid-announcement**, and raising `IsDucking:true` for a stop hands the handler a source whose priority entry is already deleted, turning a **stop into a preemption**. Both are why the transition field exists.

**Third rewrite of the same two ducking tripwire files in three PRs** (`DuckingServiceTests`, `DuckingServiceCharacterizationTests`).

⛔ **`EventPlaybackState.Waiting` goes at the END of the enum**, and `APlaybackStartedUnderAHigherPrioritySourceStillMixes_TODAY` is **updated, never deleted**. One new key, `GvMedia:MaxQueuedWaitSeconds` (30) — ⚠ read `PHN-1b` **C-14** first.

⚠ **TWO THINGS THE PLANNING PASS FOUND THAT `PHN-1e` §5 DID NOT, both in plan §0.4.**

**C-56:** `SleepService`'s stop is an **allow-list** (`SleepService.cs:356-358`) while `EventPlaybackSnapshotDto.IsLive` is a **deny-list** (`ApiModels.cs:1522`), so adding `Waiting` silently removes it from ADR §7.5's `/sleep` rule while adding it to the circuit backstop for free — a queued playback would then start audio up to 30 s after the panel goes dark, on `EmptyLayout`, with no stop control anywhere on screen.

**C-57:** the wait adds two throwing exits between acquisition and `TryAdopt`, and neither `TearDownAsync` nor `FailAsync` can release an *unadopted* source — so without a `DisposeOrphanAsync` guard the `RemoteMedia` arm leaks an open `FileStream` over the cached recording.

⭐ **And one thing that got SMALLER:** `Waiting` needs **no `Radio.Web` change and no broadcast change at all** (C-64) — `.ToString()` on the hub plus `IsLive`'s deny-list carry it, which is C-47's payoff arriving. Est.

**2.5-3 d**.

---

### PHN-2 — ADR-029 PR 6 — retire the `<audio>` element (Feature A).

| Field | Value |
|---|---|
| Status | ✅ [#566](https://github.com/mmackelprang/RTest/pull/566) |
| Plan | [`design/plans/PHN-2-retire-the-audio-element.md`](../design/plans/PHN-2-retire-the-audio-element.md) |
| Spec / handoff | [ADR-029 Feature A](../../docs/decisions/2026-08-03-gv-audio-through-engine.md) · [handoff §Cross-1…5, §A](../design-handoffs/HANDOFF-phone-console-audio-and-canned-replies.md) · [arc breakdown row 6](../design/plans/PHN-arc-pr-breakdown.md) |
| Depends on | ✅ **MET — `PHN-1f` merged 2026-09-04** as [#564](https://github.com/mmackelprang/RTest/pull/564). Claimed by the Builder cycle of 2026-09-05. |
| Branch | `feat/phn-2-retire-audio-element` |

**ADR-029 PR 6 — retire the `<audio>` element (Feature A).** 🔴 **P0, `O6`, sixth of the eight-PR phone arc, the LAST OPEN P0 on the GA punch list, and the first PR of this arc a user can hear.** `VoicemailPlayer.razor:8` is an HTML5 `<audio>` pointed straight at the GV bridge, so the **browser** fetches and decodes voicemail — bypassing mute, master volume, balance, ducking and Cast routing. Owner decision **`D17`** establishes this is **live behaviour today, not a latent risk**: press play while the radio is on and two sounds run in the room at full level each. This row spends the seam PRs 1–5b built and shipped dark: the element, `wwwroot/js/voicemail-player.js`'s player half and `GvBridgeApiService.GetVoicemailAudioUrl` go **together**; the transport becomes a view of the server snapshot driven through `POST /api/audio/events`; a **console-playback chip** lands in `.topbar-primary` (handoff §Cross-3) as the global stop control that earns *"playback survives navigation"*; **`GvMedia:Enabled` flips `true`** in `src/Radio.API/appsettings.json`, which the deploy overwrites and therefore reaches every box. Also renders `PHN-1f`'s `Waiting` state — **`D28`'s queue is live on the appliance today and nothing shows it** — and adds the `TTSEventSource.Position` override `PHN-1e` §5.2 assigned here.

⭐ **THE OWNER UAT SCRIPT IS [`design/plans/PHN-2-retire-the-audio-element.md` §3](../design/plans/PHN-2-retire-the-audio-element.md#3-owner-uat--feature-a) — a fifteen-minute script written to be read on its own, at the cabinet, by someone who has not read the plan.** Part 0 = two failure modes mistakable for defects (the GV blackout probe; **Cast making the cabinet go quiet is a PASS**); Part 1 = six pre-flight steps incl. the `InterServiceAuthKey` check; Part 2 = U1–U4, the four checks that settle Feature A (ducking, mute, master volume, Cast); Part 3 = four optional; Part 4 = what to capture on a fail.

⚠ **PRE-FLIGHT BEFORE FLIPPING `GvMedia:Enabled` ON THE BOX, and it is a numbered step, not a footnote:** check whether RotaryPhone's `InterServiceAuthKey` is set **on the appliance** — the repo cannot tell you, `GVBridgeConfig.cs:81-82` instructs storing it outside source. Its gate ships default-off, but if it has been set, **every** fetch returns 401 → `MediaUnauthorized` until `GvMedia:AuthKey` matches, across **two** `appsettings.Production.json` files the deploy does not re-seed. Runbook: `design/INTEGRATIONS.md:961-973`.

⚠ **THIS ROW CARRIES THE PHONE ARC'S ENTIRE VERIFICATION DEBT — fourteen deferred items, inventoried in plan §2.2** and labelled `SOUND` (a human confirmed the room changed) or `PATH` (the code path ran), because `AudioFileEventSource.PlayCoreAsync:175-184` selects a **silent simulation** (`PlaybackLoopAsync:261-271`) when no playback service is present and reports a clean completion having produced no audio, at **Debug**, which since `LOG-11` never reaches the journal.

**A green "it completed" is the least trustworthy evidence available here.** ⚠ **A `MediaNotFound` during UAT is as likely to be the GV auth blackout as a bad id** — six distinct transient conditions reach RotaryPhone's 404 because `FindNodeAsync` never checks its list's `Succeeded` flag. Record the wall-clock time of every failure and retry after five minutes before concluding anything.

⚠ **`UI-6` does not block this row and the reason is NOT the punch list's.** Plan §0.6 introduces a `ConsolePlaybackState` singleton so `AudioStateStore.EventPlaybackChanged` keeps **exactly one** subscriber for the life of the process; the obvious two-component design would have taken it to two per circuit — four with two browsers open.

**If a future row adds a second subscriber to that event, that argument expires with it.**

**Est. 3–4 d.**

---

### OPS-7 — The deploy's Production-config seed can silently destroy `RotaryPhone:Gv:AuthKey`.

| Field | Value |
|---|---|
| Status | ✅ |
| Plan | [`OPS-7-production-config-seed-guard.md`](../design/plans/OPS-7-production-config-seed-guard.md) |
| Spec / handoff | [`PHN-2` plan §0.4 C-81](../design/plans/PHN-2-retire-the-audio-element.md) |
| Depends on | [#570](https://github.com/mmackelprang/RTest/pull/570), merge commit `47056cda` |
| Branch | `fix/deploy-production-config-seed-guard` |

**The deploy's Production-config seed can silently destroy `RotaryPhone:Gv:AuthKey`.**

🟡 **P2 — dormant on `radio`, live on the next box provisioned.** `Deploy-ToLinux.ps1:222` guards the seed on **`api/`**'s file only (`test -f $TargetPath/api/appsettings.Production.json`), while `:226` copies the seed into **both** `api/` and `web/`. A box whose api overlay is absent while its web overlay is present therefore has the web file overwritten with the api seed — and the web file is where `RotaryPhone:Gv:AuthKey` lives, which is the key `PHN-2` made load-bearing.

**Fix:** guard each destination independently, or seed only the directory whose file is missing.

⚠ **Found by `PHN-2`'s planning pass and deliberately NOT folded into it** — different mechanism (PowerShell deploy sequencing, not a Blazor surface), different verification (a second box or a deliberately-removed file, not a listening test), and a change that can silently destroy a secret does not belong behind a UAT about whether a voicemail ducks the radio. Filed by `PHN-2`'s Builder cycle.

**Est. 0.5 d.** ⭐ **A SECOND DEFECT IN THE SAME FOURTEEN LINES, found by this planning pass and folded in** (`C-88`): the `if ($LASTEXITCODE -ne 0) { "Remote file move failed!" }` at `:230` is positioned to guard the remote file move at `:217`, and **cannot** — `:222`'s `ssh … test -f` overwrites `$LASTEXITCODE` first, and since **both** `$configDir` values ship an `appsettings.Production.json`, `:221`'s `Test-Path` is always true, so `:222` always runs. A genuine failure of the file move is **always** masked, and the message names the wrong step.

⚠ **The verification is the reason this got its own plan file rather than a plan-in-the-row: the obvious test — run the deploy and look — is the one that can destroy the secret.** The plan's §3 uses the script's own `-TargetPath` parameter to run against a scratch install path with a sentinel file, and **runs the pre-fix mutation first** so the defect is observed rather than read.

⚠ **`-TargetPath` does NOT isolate everything** — the WirePlumber block at `:299-318` is parameterised by neither `-TargetPath` nor `-NoRestart`, and can restart WirePlumber, cycling BT/audio on the box. Plan §3.2.

**Swept for the same shape elsewhere: one instance.** `Sync-WpRule` (`:268-297`) already guards per destination and is the exemplar the fix copies; the rsync at `:216-217` excludes the overlay from **both** directories and is correct; `setup.sh` has no seed; `Deploy-ToPi.ps1` is a pure wrapper that inherits the bug and needs no separate fix.

⚠ **CORRECTED 2026-09-05 — THIS ROW'S HEADLINE CLAIM IS FALSE OF EVERY BOX TODAY. It is appended rather than edited into the sentences above, because what the claim did is more useful than what it said.** *The row asserted, and still reads above:* **"can silently destroy `RotaryPhone:Gv:AuthKey`"**, and *"the web file is where `RotaryPhone:Gv:AuthKey` lives, which is the key `PHN-2` made load-bearing"*.

**Measured 2026-09-05, each by opening the file:** `src/Radio.Web/appsettings.Production.json` does carry a `RotaryPhone.Gv.AuthKey` slot, and its value is `""`; the deployed **web** overlay on `radio` is **75 bytes** holding only `RotaryPhone:Gv:MarkReadEnabled`; the deployed **api** overlay is 1,057 bytes of audio-device config; `grep -c AuthKey` returns **0 on both**; and `deploy/debian-x64/appsettings.Production.json` — the seed — has no `RotaryPhone` section at all. So the web overlay is **where the key belongs, not what it holds.** What the overwrite destroys **today** is *operator-authored config*, not a secret: `MarkReadEnabled` on the web side, and on the api side a `Devices:Radio:USBPort` of `AB13X` that appears in no file in this repo and is not reconstructible from it.

**The `AuthKey` exposure is prospective** — real once `PHN-2`'s gate is set, which `PHN-2`'s own row records as shipping default-off.

**The defect, the fix, the est. and the P2 tier are unchanged; only the stakes were overstated.**

⭐ **THE PROPAGATION IS THE FINDING, NOT THE CORRECTION.** The claim crossed **three documents before anyone opened the file**.

**(1) This row** asserted it. **(2) [`OPS-7`'s plan](../design/plans/OPS-7-production-config-seed-guard.md) repeated it** (*"`src/Radio.Web`'s Production overlay is where `RotaryPhone:Gv:AuthKey` lives"*) — and did more than repeat it, it **prescribed the code comment that would carry it onward**.

**(3) The Builder wrote that comment verbatim** into `Deploy-ToLinux.ps1` (*"That file holds RotaryPhone:Gv:AuthKey … the overwrite deleted the key … inter-service auth silently off"*) — **three lines from a comment it had already corrected on the same branch**.

⚠ **The Builder did not invent it; it transcribed the plan** — which is why `CLAUDE.md` § *Pre-Merge Review* makes the *reason* a claim is safe the thing to check, rather than the claim's plausibility. Every link here was plausible, and the first three all skipped the same thirty-second check.

**A second reviewer caught the leaf** and `039a1464` fixed the comment on #570's branch — **but correcting the leaf does not correct the root**, and the root is what the next Builder reads.

⚠ **THE PLAN AT ITS `:48` STILL CARRIES THE CLAIM AND IS DELIBERATELY NOT EDITED HERE.** That file is being modified on #570's open branch; correcting it from `main` would collide with an in-flight PR for no gain.

**It is follow-up work for #570's owner, recorded rather than silently left.** This is not an isolated lapse and this row does not invent a count it did not verify: the `TTS-11` row below carries its own *"CORRECTED AT MERGE"* block for **three** claims that did not survive the build, filed the same day.

⛔ **STATUS DELIBERATELY UNCHANGED.** `OPS-7` is in flight on [#570](https://github.com/mmackelprang/RTest/pull/570) awaiting the owner — this is a record correction, not a re-tier, and nothing here changes what that PR should do.

---

### OPS-8 — SHIPPED as [#576](https://github.com/mmackelprang/RTest/pull/576), merged 2026-09-05.

| Field | Value |
|---|---|
| Status | ✅ [#576](https://github.com/mmackelprang/RTest/pull/576) |
| Plan | *plan-in-the-row, as filed — [#576](https://github.com/mmackelprang/RTest/pull/576)* |
| Spec / handoff | [`design/FUTURE-WORK.md`](../../docs/known-issues-and-future-work.md) §25 · punch list [§5](../handoffs/HANDOFF-GA-PUNCH-LIST.md) · the `OPS-7` row above |
| Depends on | — **independent of `OPS-7`**: different file, different script, no shared lines |
| Branch | `fix/deploy-to-pi-preserve-production-overlays` |

✅ **SHIPPED as [#576](https://github.com/mmackelprang/RTest/pull/576), merged 2026-09-05.** Both `sudo rsync --delete` calls carry `--exclude='appsettings.Production.json'` and a per-destination seed block fills the file in from `deploy/raspberry-pi/`. The row's central claim held: the two flags alone were **not** the fix.

⭐ **THE ROW ASKED FOR A PORT OF THE POST-`OPS-7` SHAPE AND THE REVIEW PROVED THAT SHAPE IS ITSELF UNSAFE.** Ported faithfully, the probe infers absence from a **missing line**, so an unterminated remote banner, CRLF, or a masked remote-side error reads as “absent” and seeds **over** a present overlay — measured on this PR's own first commit (harness case F: `api` `3a49d9f5388e` → `68ba7537fa82`, **exit 0**; the CRLF case destroyed **both**). The merged form demands an explicit `PRESENT:`/`ABSENT:` verdict per destination.

**`Deploy-ToLinux.ps1` still carries the unsafe shape** — `FUTURE-WORK` §28, filed not queued.

⚠ **Verified off-box only**: the real region run under WSL with **real rsync 3.2.7**, `ssh`/`scp`/`sudo`/`chown` shimmed, 3 variants × 8 cases × 24 assertions, instrument validated against the pre-PR script first.

**The `chown radio:radio` was never executed**, and `OPS-7`'s real-`ssh` route was not taken.

⚠ **Fresh-Pi behaviour change disclosed**: `api/` now receives an overlay pinning `PreferredDeviceId` to `playback-12` and Cast to `DirectChannel` — convergent with `Deploy-ToPi.ps1`, which already seeds the same file. — *original finding:* **`deploy-to-pi.sh` destroys BOTH Production overlays on every run, and ships nothing that could restore them.**

🟡 **P2 — argued against punch list §1 in [§5](../handoffs/HANDOFF-GA-PUNCH-LIST.md) rather than asserted here, and it lands at P2 for the *opposite* reason `OPS-7` does.**

⭐ **IT OUTRANKS `OPS-7` ON MECHANISM AND IS NARROWER ON REACH; both halves are load-bearing.** `OPS-7` needs a divergent box state to bite — an api overlay absent while a web overlay is present. This needs **nothing.** `deploy/deploy-to-pi.sh:114-115` runs `sudo rsync -a --delete` into `$PI_PATH/api/` and `$PI_PATH/web/` with **no `--exclude` on either**, so it destroys operator-authored Production config on **every run, unconditionally**. Its twin at `Deploy-ToLinux.ps1:217` applies `--exclude='appsettings.Production.json'` to **both** invocations on that one line; this script applies it to **neither**, and carries no seed block at all. `set -euo pipefail` does not help — rsync succeeds at doing the wrong thing.

**Not dead code:** `deploy/DEPLOYMENT.md` § *Verifying the Deployed Commit* calls it one of *"Both deploy scripts"*.

⚠ **THE TWO HALVES FAIL DIFFERENTLY, AND THE DIFFERENCE IS THE USEFUL PART OF THIS ROW.**

**`api/` is deleted outright** — `src/Radio.API/` ships no `appsettings.Production.json` (only `appsettings.json` and `appsettings.Development.json`), so `--delete` removes the operator's file and **nothing replaces it**.

**`web/` is overwritten** — `src/Radio.Web/appsettings.Production.json` **is** tracked and `Microsoft.NET.Sdk.Web` auto-includes `appsettings*.json`, so it reaches the publish output and rsync copies it over the operator's file, carrying `"RotaryPhone": { … "Gv": { "AuthKey": "" } }` — an **empty** key.

⭐ **THE DELETION IS LOUDER; THE SILENT REPLACEMENT IS THE ONE THAT WOULD PASS A CASUAL LOOK.** An absent file shows up in `ls`; a present, well-formed, tracked-looking file that has quietly zeroed the key does not — the service simply comes up with inter-service auth off, which is the identical end state `OPS-7` was filed over.

⚠ **Note the tense, and read the `OPS-7` row's correction above before repeating this claim in the present tense — four documents already did.** What this destroys **today** is *operator-authored config*: the api overlay is the one with real content (on `radio`, measured 2026-09-05, 1,057 bytes including a `Devices:Radio:USBPort` that exists in no repo file), and the web overlay on that box is 75 bytes of `MarkReadEnabled`. `RotaryPhone:Gv:AuthKey` joins the loss **only once `PHN-2`'s gate is set** — and when it does, this path replaces it with `""` rather than removing it, so the file still looks right.

⛔ **NOT FIXED BY ADDING THE TWO `--exclude` FLAGS, and that is why the finding Builder left it.** The exclude and the seed are a **matched pair** — `Deploy-ToLinux.ps1` carries both — so an exclude alone would leave a freshly provisioned Pi with no web overlay at all. The work is the two flags **plus** a seed block ported from the **post-`OPS-7`** shape (the block under the `GUARDED PER DESTINATION, NOT ONCE FOR BOTH` comment); ⚠ **a naive port of the pre-`OPS-7` block recreates the exact bug #570 is closing.** And the verification needs an **ARM target the finding Builder could not exercise**, with a live Pi run risking the very overlay under discussion — `OPS-7`'s off-box approach against a scratch `-TargetPath` is the honest route and ports here.

⚠ **`FUTURE-WORK` §26 is deliberately NOT folded into this row** — reasoning in `OPS-9` below.

**Technical detail is kept in `design/FUTURE-WORK.md` §25 rather than duplicated here.**

**Est. 0.5–1 d**, most of it the off-box harness rather than the nine lines of script.

---

### OPS-9 — A failed `scp` is masked by the `ssh` on the next line, twice, in `Deploy-ToLinux.ps1`.

| Field | Value |
|---|---|
| Status | ✅ [#574](https://github.com/mmackelprang/RTest/pull/574) |
| Plan | *plan-in-the-row, as filed — [#574](https://github.com/mmackelprang/RTest/pull/574)* |
| Spec / handoff | [`design/FUTURE-WORK.md`](../../docs/known-issues-and-future-work.md) §26 · the `OPS-7` row above (`C-88`, the same defect class) |
| Depends on | ✅ **UNBLOCKED 2026-09-05** — its condition was `OPS-7` / [#570](https://github.com/mmackelprang/RTest/pull/570) merging, which it did as merge commit `47056cda`. The overlapping region is settled: `OPS-7` rewrote the config-seed block and captured `$moveExit`; `OPS-9`’s two sites (`:194-198`, `:205-212`) are on the scp fallback path and were deliberately left untouched. Claimable. |
| Branch | `fix/deploy-tolinux-scp-exit-code` |

**A failed `scp` is masked by the `ssh` on the next line, twice, in `Deploy-ToLinux.ps1`.**

🟡 **P2, latent — the same `$LASTEXITCODE`-at-a-distance class as `OPS-7`'s `C-88`, in the same file, on the one path `C-88` did not touch.** On the scp fallback (`:192-199` for API, `:205-212` for Web) the script runs `scp -r …`, then an `ssh` whose remote compound ends in `rm -rf` and sends both `mv`s' errors to `/dev/null`, and *then* tests `$LASTEXITCODE`. The check's message names the **transfer** (*"API sync failed!"* / *"Web sync failed!"*) while the value it reads belongs to the **tidy-up**, which returns 0 whether or not the directory existed — so a transfer that moved nothing reports success. `$ErrorActionPreference = "Stop"` does not rescue it: whether a native command's non-zero exit throws is governed by `$PSNativeCommandUseErrorActionPreference`, **`$false` on this box** (measured, PowerShell 7.6.5), and setting it `$true` would change every other `$LASTEXITCODE` check in the file — so it is not a local fix.

**Fix:** capture `$xferExit = $LASTEXITCODE` on the line immediately after each `scp` and test that, exactly as `OPS-7` did for the file move, keeping the tidy-up's own result separate.

⚠ **Reached only when `rsync` is absent from PATH** (`$useRsync` false), which is why it has not bitten — on the rsync path the last native call before the check *is* the rsync and the check is correct.

⚠ **Verify before tightening:** promoting a previously-ignored exit code to an `exit 1` can start failing deploys that currently succeed; exercise the fallback by making `rsync` temporarily unavailable rather than assuming.

⭐ **DELIBERATELY NOT FOLDED INTO `OPS-8`, and the reason is ordering rather than taxonomy.** Different file, different language, different trigger (latent-on-a-rare-path vs. unconditional-on-every-run), different blast radius (masks an error vs. destroys config) and a different verification environment (drop `rsync` from PATH on the x64 host vs. stand up an ARM target). Decisively: **this fix edits `Deploy-ToLinux.ps1`, which `OPS-7`/[#570](https://github.com/mmackelprang/RTest/pull/570) is rewriting right now** — folding it into `OPS-8` would make an otherwise independent row wait on that PR, and folding it the other way would put one row across two languages and two target architectures with nothing in common but the word *deploy*.

⚠ **🔒 NOT CLAIMABLE UNTIL #570 MERGES** — it touches lines that PR is moving. **Flip 🔒 → 📋 when #570 merges**, and re-verify the two line ranges against the merged file before starting; `OPS-7` already moved this region twice.

**Technical detail: `design/FUTURE-WORK.md` §26. Est. 2–3 h.**

---

### TTS-11 — The console keeps a plaintext copy of everything it says out loud.

| Field | Value |
|---|---|
| Status | ✅ [#569](https://github.com/mmackelprang/RTest/pull/569) |
| Plan | [`TTS-11-no-user-text-at-rest-in-the-log.md`](../design/plans/TTS-11-no-user-text-at-rest-in-the-log.md) |
| Spec / handoff | punch list [§4.4](../handoffs/HANDOFF-GA-PUNCH-LIST.md) · `design/FUTURE-WORK.md` § *TTS seam* item 5 |
| Depends on | — |
| Branch | [#569](https://github.com/mmackelprang/RTest/pull/569) |

**The console keeps a plaintext copy of everything it says out loud.** 🟠 **P1 — punch list §4.4 (`docs/HANDOFF-GA-PUNCH-LIST.md:1076`).** Since `LOG-11` the API's Information lines go to the **file sink**, and `src/Radio.API/appsettings.json:17-18` sets `"Override": { "Radio": "Information" }` — so an SMS body the console reads aloud is left **at rest on an appliance in a family home**, and `GET /api/system/logs` renders it in Settings → Logs with `Info` one dropdown away.

⭐ **THE ROW WAS FILED FOR THREE PATHS. THERE ARE ELEVEN, AND THE TWO WORST WERE NOT AMONG THE THREE.** `AnnouncementService.cs:40` logs the message **untruncated** — every other site clips to 47 or 50 characters, this one does not, and it is the shared entry point for `NotificationsController` and phone-call announcements. And `SoundFlowMasterMixer.cs:101-103` logs `source.Name` from **generic mixer code that has no idea it is holding speech** — `TTSEventSource` is the only `IAudioSource` whose `Name` embeds user text (`$"TTS: {first 47 chars}"`). That reframes the defect: it is not three lines that each chose to log text, it is **one property — a display name that is really user content — plus a habit of logging payloads**, so any code that logs an audio source's name is a leak, present or future. Full inventory in plan §0.2.

⚠ **Two line numbers in the punch-list row are stale and are corrected in the plan, not in the punch list** (`C-82`, `C-84`): the ducking argument is at **`AudioManager.cs:515`**, not `:501` — `:499`/`:501` are comment prose after `PHN-1f`/`PHN-2` edited the method — and the whole-string line is **`TTSEventSource.cs:109`**, not `:92`. The row hedged correctly by quoting the statement, which is what let both be re-found.

**A second `AudioManager` site at `:523-525` (`C-83`) and a second mixer site at `:117-119` were never filed at all.**

⭐ **Decision — what replaces the content:** a hash prefix **plus** a length, `txt:9f2ab41c/142`, in the shape `GvMediaCache.MaskFor` already establishes; and for the four `.Name` sites, **drop the name and log `Type` + `Id` instead** (the mixer already logs `Id`, so `Name` is redundant there today).

**This makes diagnosis better, not worse:** today three sites truncate the same utterance at 50, 47 and not-at-all, so an operator cannot tell they are one event — a stable token makes the chain traceable for the first time, and `Id` joins a ducking line to its mixer line.

⚠ **The helper's doc must say it is a correlation token, NOT a confidentiality boundary** — announcement text has a small candidate space and a short utterance's hash is recoverable by enumeration.

**Est. 1.5 d, not the 0.5 h on the punch list** — that estimate was honest for three lines.

⚠ **`NeitherTheTextNorTheRawMediaIdReachesAnyLogLineThisSeamWrites` MUST NOT be widened** — `TTSFactory` news up its own `HttpClient`, so a real factory still cannot run offline and the harness still cannot observe the wider property. Plan §4.6.

⚠ **CORRECTED AT MERGE 2026-09-05 — three claims in this row did not survive the build, and they are corrected here rather than silently left.** (1) **There were TWELVE sites, not eleven.** `AudioController.cs:413` logged `GetActiveSources().Select(s => s.Name)` **at `Warning`** — the only one of the twelve above Information, so it reached journald as well as the file sink. Found by an adversarial reviewer during the build, not by the planning sweep. (2) **"The mixer already logs `Id`, so `Name` is redundant there today" is FALSE for one pair** — `Id` is `$"{Type}-{guid}"`, so `{SourceType}` adds nothing to that line, and `RadioAudioSource` and `SDRRadioAudioSource` **both** return `AudioSourceType.Radio` with different `Name`s, so the line lost the only field telling RF320 from RTL-SDR. The change stands; the loss is bounded because `AudioManager.cs:230` still logs `Name` on the primary path. (3) **"`Id` joins a ducking line to its mixer line" is FALSE** — no path emits both lines for the same source (`AnnouncementService` and `EventPlaybackService` duck but never `AddSource`; `SourcesController.PlayTTSEvent` adds but never ducks). `Id` was kept as independently useful; the justification was wrong. Plan `C-90`/`C-91`/`C-92`.

---

### PHN-4 — NEW 2026-09-05 — Feature C is no longer a feature. Delete the composer, ship the honest pill.

| Field | Value |
|---|---|
| Status | ✅ [#578](https://github.com/mmackelprang/RTest/pull/578) |
| Plan | *plan-in-the-row; shipped as [#578](https://github.com/mmackelprang/RTest/pull/578)* |
| Spec / handoff | [handoff §C4/C6](../design-handoffs/HANDOFF-phone-console-audio-and-canned-replies.md) (the gate table at `:567-574`, and `:582` — *"3a is the state this feature actually ships in"*) · punch list [§4.4 + §7 `D31`](../handoffs/HANDOFF-GA-PUNCH-LIST.md) |
| Depends on | **`D31`** ✅ MET (the decision is the dependency). **Independent of parked `GV-5`** — this row deletes the composer that row would have fixed. |
| Branch | `fix/phn4-replies-are-off` |

⭐ **NEW 2026-09-05 — Feature C is no longer a feature. Delete the composer, ship the honest pill.**

🟠 **P1, punch list §4.4** — filed by owner decision **`D31`** (*replies stay off*), which converts the canned-replies row from a 2–3 d feature into a **~0.5 d cleanup**.

🔵 **THE ID IS A PLANNER JUDGEMENT AWAITING OWNER RATIFICATION — read [punch list §9's `PHN-4` note](../handoffs/HANDOFF-GA-PUNCH-LIST.md) before citing it anywhere else.** `PHN-4` was a token appearing in **exactly two places**, both in the punch list, that **never had a row**; it was **adopted** (the §9 traceability row maps the canned-replies handoff to `PHN-1…PHN-4`, `PHN-3` is explicitly Feature B, `PHN-5` was minted past it) rather than a parallel id minted, and the alternative was rejected on the record.

**If the owner renames it, only the punch list and this file change** — nothing else cites it.

**WHAT GOES** (`src/Radio.Web/Components/Pages/PhoneTextsPanel.razor`, all line numbers **re-verify before editing — this file is 442 lines and `GV-9` may move them**): the `ComposeBar()` fragment `:259-279` and both call sites `:101` / `:138`; the recipient field + inline validation `:118-129`; `_composingNew` `:237`, `StartNew` `:294-300`, `CancelNew` `:302-306`, `_recipient`/`_recipientError` `:235-236`, `OnRecipientInput` `:318-323`; the draft path — `_draft` `:234`, `OnDraftInput` `:312-316`, `CanSend` `:244-247`, `SendDraftAsync` `:325-394`, `RetrySend` `:396-404`; the `New message` button `:177`; and CSS `design-system.css:5916-5934`.

**WHAT LANDS:** Designer's tier-**3a** amber pill — **`Replies are turned off.`** — as the unconditional resting state, which also closes UAT **F-3** (a disabled input with no stated reason) and answers the handoff's open **Q3**.

⛔ **THREE TRAPS, EACH VERIFIED BY OPENING THE FILE, BECAUSE THE ORIGINAL SCOPING BRIEF GOT ALL THREE WRONG.**

**(1) `.texts-compose` (`design-system.css:5928-5933`) MUST SURVIVE** — it is the compose-bar container used at `PhoneTextsPanel.razor:262` (goes) **and `:275`** (the degraded-pill wrapper this row keeps).

**(2) DO NOT DELETE `design-system.css:5842-5859`** — an earlier scoping pass cited that range as the dead CSS and **it is live**: `.skeleton-feed-chip`, `.msg-list`, `.msg-bubble`, referenced from `MessageBubble.razor:8`, `PhoneTextsPanel.razor:36`/`:53`/`:131`/`:154`, `PhoneMessagesPanel.razor:580`.

**Deleting it breaks every message bubble and both loading skeletons.** **(3) TWO ITEMS ON THE HANDOFF'S REMOVAL LIST DO NOT EXIST** — there is **no segment/character counter** anywhere in `src/Radio.Web/Components/`, and **no `＋ New` button** (cited to the design spec, never built; the only affordance is `New message` at `:177`).

**Do not hunt for them and do not report the row incomplete for their absence.**

⭐ **THIS TAKES THE REPO'S ONLY `data-keyboard` CONSUMER TO ZERO.** `PhoneTextsPanel.razor:122` (`inputmode="tel" data-keyboard="numeric"`) is the sole element in `src/` carrying the attribute; `wwwroot/js/virtual-keyboard.js:328` reads it. Afterwards the on-screen keyboard's numeric-layout branch has **no caller** — **decide deliberately** whether that branch goes too, rather than leaving it orphaned; either answer is defensible, silence is not.

⚠ **Tests will need editing, not just deleting:** `tests/Radio.Web.Tests/Components/PhoneTextsPanelTests.cs` asserts `.compose-send-enabled` at `:64`, `:89`, `:107`, `:118` and `.texts-compose-input` at `:92`, `:106`. Note `.compose-send-enabled` **has no CSS rule anywhere** — it is markup-only and asserted only by those tests.

⚠ **ORDERING WITH `GV-9`, not a dependency:** `PhoneTextsPanel.razor:175-177` puts the send-gated `New message` button **inside the empty-state block `GV-9` hardens**. Claim them in either order; **do not run them concurrently.**

⚠ **Three of Feature C's six gate branches never worked and two never will** — branch **1** (`!ThreadIsRepliable`) needs `GvCounterparty`, **zero matches in `src/` and `tests/`**, which was parked `GV-5`'s to build; branch **3b** (`_serverSendDark`) needs a `409 send_disabled` read that `GvBridgeSendService` cannot do (seven string literals, none an error code, only `429` inspected).

**Branch 2 is the one NOT to over-claim** — its symbol is absent but its state already renders at `:61`.

🔵 **ONE SCOPE CALL FOR THIS ROW'S PLANNER, and it is bigger than it looks: this row deletes `GvBridgeSendService`'s LAST CONSUMER, leaving the whole 92-line class dead.** That file is consumed by exactly one other file — this one (`:5`, `:175`, `:245`, `:263`, `:268`, and `:361`, the sole `SendAsync` call site) — plus `Program.cs:370`.

**Recommendation: delete it here**; full argument, the ADR-028 reconstruction counter-argument, and the two stale comments inside it are in § *Documented fast-follows*.

⚠ **Regardless of that call, `SendNotAvailableException`'s message at `GvBridgeSendService.cs:14` — `"Texting send is coming soon."` — must not survive `D31` unchanged**; it promises a feature that is never coming.

**Est. 0.5 d** (add ~1 h if the service is deleted too).

---

### GV-9 — Texts surface polish: an overflow, a 20px jump, and a guard the dead copy never got.

| Field | Value |
|---|---|
| Status | ✅ [#608](https://github.com/mmackelprang/RTest/pull/608) |
| Plan | [`GV-9-texts-surface-polish.md`](../design/plans/GV-9-texts-surface-polish.md) |
| Spec / handoff | [UAT F-4/F-7](../uat/2026-07-31-gv-live-data/REPORT.md) · [GV-8 UAT](../uat/2026-07-31-gv8-error-state/REPORT.md) · [handoff](../design-handoffs/HANDOFF-phone-dark-theme-and-scrollbars.md) |
| Depends on | **GV-3** ✅ |
| Branch | `fix/gv-texts-polish-overflow-unread-align` |

**Detail: [`queue/GV-9.md`](GV-9.md).**

Shipped 2026-09-08, 11 commits. F-4 overflow on `.texts-conv-number` (wrapped to 2 lines before, 1
line with a real ellipsis after), the F-7 alignment so read and unread rows share a left edge
(measured x=91 vs x=111 before, all five at 111 after), and the structural guard the dead-thread copy
had but the live rows did not.

⭐ **The merge was held for the owner, and correctly.** Every gate was green; what was held was a
*visible, unrequested* change — read rows move 20 px right. Approved by the owner 2026-09-08.

⚠ **The pre-merge reviewer's HIGH finding is the one worth remembering.** The structural tripwire
covered only the **dead** copy, while the three **live** rows — the only place F-7 is reachable — had
zero coverage, and plan §5 designates that test the tripwire against `GV-7`, which restructures
exactly the live surface. Fixed with three live-site tests; the fixer then *demonstrated* the premise
by showing the pre-existing test stayed green under both mutations.

All four mutations failed exactly their specified test: reverting to a bare `else if (Error)`, deleting
the branch, always emitting the dot, and nesting dot/identity deeper. ⚠ **F-4 is only observable at the
real 520 px pane width** — a wider harness column gives an ellipsis nowhere to engage, before or after.

**Copilot was quota-blocked**, so the dispatched reviewer plus the `llm-review` CI workflow
(`qwen2.5-coder:14b`, `NO FINDINGS`) were the review. ⚠ The Builder reported finding *no* local LLM
reviewer — it looked for a hook rather than the CI workflow shipped in
[#591](https://github.com/mmackelprang/RTest/pull/591), which did run on this PR.

⚠ **`GV-7` shares this surface and must not run concurrently**; its planner must not delete the four
structural tests as "odd assertions".

### OPS-2 — Pin the six floating package versions.

| Field | Value |
|---|---|
| Status | ✅ [#585](https://github.com/mmackelprang/RTest/pull/585) |
| Plan | [`OPS-2-pin-the-six-floating-package-versions.md`](../design/plans/OPS-2-pin-the-six-floating-package-versions.md) |
| Spec / handoff | _no spec doc — the diagnosis was in the row_ |
| Depends on | — |
| Branch | `chore/pin-floating-package-versions` |

**Detail: [`queue/OPS-2.md`](OPS-2.md).**

⚠ **First row to ship after the 2026-09-06 restructure, so it sets a convention that restructure did
not specify: a shipped row's prose stays in its dossier and is linked from here, rather than being
inlined.** Every entry above has inline prose because those rows were archived *before* dossiers
existed. Inlining this one would duplicate a live file and count as a content edit. If the owner
prefers inlining, this is the row to change while there is only one of them.

Shipped 2026-09-06. Six packages across seven `PackageReference` lines in three files, pinned to the
versions that already resolved — no upgrades. Verified two independent ways (`dotnet list package`
and `obj/project.assets.json`), and the entire `libraries` block including every SHA-512 content hash
is byte-identical before and after in all three projects (48 / 46 / 62 distinct identities).

Per-TFM ambiguity closed by measurement rather than argument: `radio` has .NET 10.0.111 but no `git`,
so the planned shallow clone was impossible; a minimal `net10.0` probe was restored on the appliance
itself and deleted, confirming all six resolve identically on the real deployment target.

⚠ **Merged on local gates with CI unavailable.** The self-hosted `appserver-rtest` runner went offline
~13:32 UTC and every run since is queued. `build.yml:13-15` states CI is **advisory** and names the
Builder's local `dotnet build` / `dotnet test` as the merge-blocking truth, and the owner authorised
the merge on that basis.

Two of the plan's own claims did not survive execution, both recorded rather than smoothed over:
`--outdated --highest-minor` is **not** empty (15 packages listed) — though none of the six floats
appears, so the substance held — and the stated 53-warning baseline was stale. The real baseline is
**47**, measured on `main` with an identical `IDE0011` histogram, and is now corrected in `CLAUDE.md`.

**Follow-up worth a row:** three of the wildcards were *capping*, not tracking. `Radzen.Blazor` is now
pinned at 6.6.4 while 11.3.2 is current — five majors behind — and both Serilog packages sit behind
10.0.0. The pin records that gap; it did not cause it.

---

### TEST-7 — A `TimeProvider` seam for `NowPlayingPanel`'s two hardcoded debounce timers.

| Field | Value |
|---|---|
| Status | ✅ [#592](https://github.com/mmackelprang/RTest/pull/592) |
| Plan | [`TEST-7-timeprovider-seam-for-nowplayingpanel.md`](../design/plans/TEST-7-timeprovider-seam-for-nowplayingpanel.md) |
| Spec / handoff | [punch list §4.6 `TEST-7`](../handoffs/HANDOFF-GA-PUNCH-LIST.md) |
| Depends on | — |
| Branch | `fix/test-7-nowplayingpanel-timeprovider-seam` |

**Detail: [`queue/TEST-7.md`](TEST-7.md).**

Shipped 2026-09-07. `TEST-4`'s defect, one layer out and in production code: three tests slept
`Task.Delay(1500)` against the panel's own 300 ms timer with no rendezvous, failing in **both**
directions — undershoot to 0 writes if the callback's two HTTP hops missed the window, overshoot to
2 if a stall inserted >300 ms between the un-slept setup invokes.

⭐ **The determinism gate: 200/200, 0 failures, 2,052 s wall.** 200 sequential runs of both debounce
classes — 11 tests each, **2,200 test executions** — against 32 concurrent busy loops on a 32-core
box. Every iteration reported `Total: 11, Skipped: 0`, checked explicitly because an iteration that
ran *zero* tests would also exit 0 and read as a pass. Per-iteration duration **55–144 ms, median
81 ms**, against 45 ms unloaded: the contention was real, not nominal. That is the figure this row
exists for, and it is why a single green run was not accepted as the gate. The three racing tests
slept **6.0 s** between them and now sleep none.

⚠ **The house idiom did not transfer, and that is the finding worth carrying forward.**
`EncoderHudService`'s clock seam is an optional *constructor* parameter, and a Blazor component has
no constructor — the renderer's `ComponentFactory` activates it parameterlessly. `@inject` was
rejected as the substitute for two reasons: it is a *required* resolve against a container that
registers `TimeProvider` in **neither host, deliberately**, and it would leave `Clock` **null on a
bare `new NowPlayingPanel()`**, which is exactly how the debounce tests build the panel. Shipped as
`internal TimeProvider Clock { get; set; } = TimeProvider.System;` — zero DI change, zero fixture
change. **The next component that needs a clock seam should read plan §0.4 before reaching for
`@inject`.**

⚠ **Two mechanisms, because the two failure directions need two.** A fake clock alone is half a fix
when the callback is `async void` over awaited HTTP: the clock makes an *extra* callback structurally
impossible (it cannot advance on its own), and only a completion rendezvous makes a *missing* one
impossible. `RecordingHandler.WaitForAsync` is that rendezvous, and it synchronises on the request
being **recorded** rather than on elapsed time.

⚠ **The plan says six gain tests; the source has FIVE, and five is correct.** §4.7's "eleven tests"
reconciles as 6 volume + 5 gain, and the runner agrees (`Total: 11`). Recorded here because the row
outlives the plan and the next reader should not add a sixth test to match the prose.

**Pre-merge review found no HIGH issues and the concurrency held** — the count snapshot and waiter
registration share one lock acquisition, `TrySetResult` is outside the lock, and every "exact, not
bounded" claim survived falsification. But four comments claimed more than the code did, which is
this repo's signature defect. `WaitForAsync`'s docstring said its job was to bound *how* a broken
test fails while it threw a bare `The operation has timed out.`; it now names the mismatch and dumps
the request log, verified by driving the failure path rather than reading it. The rendezvous
docstring said a caller "is asserting on state already written" without saying *whose* — it is the
handler's, not the component's, whose `async void` runs on. And this harness only **observes** where
`TEST-4`'s **parks** the component: same motivation, materially weaker guarantee, and the original
comment borrowed `TEST-4`'s authority for it.

⭐ **One finding no gate could reach, and the most valuable thing the review produced.**
`QueueVolumePreferenceSave`'s null-check-then-create is **not atomic**. It is safe — but only because
every path in arrives on Blazor's renderer synchronization context, established by walking the call
graph rather than by any test: one caller, whose one caller is bound solely to the slider's `Change`
event, with the SignalR handler `OnVolumeChangedEvent` deliberately never reaching it. Two concurrent
entries would each see a null timer, create two, leak one past `DisposeAsync`, and produce the very
write fan-out the debounce exists to prevent. The precondition is now stated in the code where a
future second caller will meet it.

**Deferred and filed rather than dropped:** `design/FUTURE-WORK.md` §29 (`_nowPlayingPollTimer` stays
on the system clock — it is armed in `OnInitializedAsync`, the one path all 45 bUnit renders
traverse) and §30 (`AudioApiService` builds two URLs with **current-culture** number formatting, so a
comma-decimal locale emits `/api/audio/sourcegain/FilePlayer/0,25` — latent only because the box is
dot-decimal).

⚠ **The plan's instruction to decrement §9's P1 open count was NOT followed, deliberately.** That
cell reads "38 listed, 33 open" and names `TEST-7` among eight §4 rows "this cell never names" — so
it was never counted, and decrementing would have made a correct number wrong. Flagged for Planner.

**First code change merged with a real CI signal since the `appserver-rtest` runner recovered** —
`build` SUCCESS on #592, where the preceding rows merged on local gates alone.

---

### GV-6 — Distinguish `409 markread_disabled` from a genuine mark-read failure.

| Field | Value |
|---|---|
| Status | ✅ [#594](https://github.com/mmackelprang/RTest/pull/594) |
| Plan | [`GV-6-distinguish-markread-disabled-from-a-real-failure.md`](../design/plans/GV-6-distinguish-markread-disabled-from-a-real-failure.md) |
| Spec / handoff | [ADR-024 §3.3](../../docs/decisions/2026-06-20-gv-mark-read-durable-readstate.md) |
| Depends on | **GV-4** ✅ (#441) |
| Branch | `fix/gv-markread-dark-409` |

**Detail: [`queue/GV-6.md`](GV-6.md).**

Shipped 2026-09-07. An `AddSingleton` `GvMarkReadDarkLatch` (one `int`, `Interlocked.Exchange`
one-shot), one `LogWarning` carrying the grep anchor `GV mark-read is dark`, and both mark methods
short-circuiting afterwards exactly as they do when our own flag is off. No UI change, no caller
change, no `.razor` file in the diff. **`D31` did not touch it** — mark-read is a different feature
behind a different flag from the parked `GV-5`, and the row was claimed as written.

⭐ **The plan's own survey was wrong, and the way it was wrong is the carry-forward.** `C-143`
claimed the new constructor parameter broke exactly two call sites, derived from
`grep 'new GvBridgeApiService('`. **That grep cannot see DI activation.** Two bUnit rigs register
the typed client and let the container build it, so the solution **compiled clean at 47/0** and then
failed 15 `PhonePage` tests at runtime with `Unable to resolve service for type
'GvMarkReadDarkLatch'`. A constructor-signature survey done by grepping for `new X(` is structurally
blind to typed-client construction, and the build gate will not catch the gap.

⚠ **The "log once" property was untested, and the test that claimed to cover it was vacuous.**
`Dark409_LogsExactlyOnce_AtWarning_AcrossBothMethods` made calls 2 and 3 return at the `IsLatched`
short-circuit, never reaching the logging method — so it proved the *latch* silences both routes,
not that `TryLatch()` logs once. Replacing the `if (_markReadDark.TryLatch())` guard with an
unconditional log left **every test in the PR passing**. Closed with a two-circuit racing test
(`Interlocked` arrival count + `TaskCompletionSource` rendezvous, no clock and no sleep; the gate
opening at N=2 is itself the proof both callers cleared `IsLatched` first) and **verified by
mutation** — under that guard-removal the new test fails and only it fails, and it re-ran 20/20.

⚠ **A test comment claimed a detection power the reviewer disproved by measurement.** The
`Parallel.For(0, 256)` latch case said a check-then-set implementation "would pass every test above
while failing this one." Against a naive `if (_b) return false; _b = true;` latch it found two
winners **0 times in 500 runs** on a 32-core box (a Barrier-gated 16-thread variant: 4 in 200).
Thread-pool ramp-up dwarfs the nanosecond race window. The test is kept unchanged as an honest
regression guard — it can never fail spuriously — but it is no longer described as a detector.

**Three of the row's own claims were corrected rather than shipped as written:** the status code was
**already** logged at `:161`/`:339`, so `409` vs `502` was never wholly indistinguishable (what was
missing is the error code, the meaning, and the once-ness); in `Radio.Web` the log **level** does not
decide journald exposure, so the **latch** and not the level is what removes volume, and this is
**not** an audio-distortion fix — nothing polls mark-read and the ceiling is human tapping speed; and
suppressing the POST saves one LAN round-trip, not any Google calls.

⚠ **UAT was not performed and could not be.** The dark path needs our flag on *and* RotaryPhone's off
simultaneously — the state ADR-024's rollout order exists to prevent — and manufacturing it means
editing RotaryPhone's config on the shared box. Unit suite plus review stood in, per the auto-merge
policy. Whether the path is reachable on `radio` today is unanswerable from the checkout; one
read-only command is recorded in the plan §4.6 for a human.

**An unrelated documentation correction rode along, named rather than slipped in:** `CLAUDE.md` now
records that `radio-web.service` sets no `SyslogLevelPrefix`/`SyslogLevel`, so **every `radio-web`
journal line is priority `info` whatever its Serilog level** and `journalctl -p warning -u radio-web`
returns none of the application's lines. This row's probe depends on it, which is why it is a
substring grep.

**Pre-merge review: 1 HIGH, 5 MEDIUM, 3 LOW, no functional defect.** Every finding was a comment
asserting more than its code — including `GvResult`'s own doc-comment, which said GV-6 "adopts this
same **type**" when this PR deliberately reuses only the discrimination rule (widening the return
types would be the caller change `C-142` forbids), and the latch's claim that "our own flag cannot
change without a restart", falsified by `reloadOnChange: true` plus the SQLite config store's change
notifier.

---

### UI-6 — `AudioStateStore` notifies N subscribers and awaits one.

| Field | Value |
|---|---|
| Status | ✅ [#596](https://github.com/mmackelprang/RTest/pull/596) |
| Plan | *plan-in-the-row — the dossier's § Detail was the handoff, as the row allowed* |
| Spec / handoff | [`PHN-1f` plan §6.2](../design/plans/PHN-1f-the-wait-then-play-queue.md) · § *`UI-6` — the tiering argument, and the two counts the deferral note got wrong* below |
| Depends on | — |
| Branch | `fix/audio-state-store-multicast-notify` |

**Detail: [`queue/UI-6.md`](UI-6.md).**

Shipped 2026-09-07. All three sites — `NotifyAsync` and the two that hand-rolled it,
`OnHubRadioStateChanged` and `OnHubSleepStateChanged` — now route through a shared
`GetInvocationList()` loop that awaits each subscriber and catches **inside** the loop, so a
synchronous throw resumes the list instead of ending it. The two hand-rolled sites had already
drifted apart (one had a `try`/`catch`, one had none), which is what argued for one implementation
rather than three. The shape is not new: `ConsolePlaybackState.cs:88-100` already used it, and
`DuckingService.cs:550-552` predicted it.

**Pre-merge review: no functional defect in the fix.** What it did surface was **three in-tree
comments the fix itself falsified** — `Program.cs:460` and `ConsolePlaybackState.cs:29`/`:35` all
cited this defect as live to justify keeping `EventPlaybackChanged` at one subscriber. Each was
corrected rather than deleted: the correctness half of the argument is retired, the cost half (N
handlers per circuit is N renders per broadcast) still stands and remains `PHN-2` §0.6's call.

⚠ **The dossier's `DuckingService.cs:481-483` anchor is stale** — those lines are fade-parameter
arithmetic. The precedent it means is `:550-552`. Left in the dossier rather than edited, since that
is Planner's artifact.

⚠ **~17 further sites carry the same `await X.Invoke()` shape and were deliberately left alone** —
`AudioStateHubService` (14), `RadioPanelToggleService.cs:64`, `DeviceDisplayStateService.cs:22`,
`PhoneUnreadState.cs:23`. Most have one subscriber today, where the shape is harmless; the hub
service is the one worth a row, because `AudioStateStore` being its sole subscriber is a fact rather
than an enforced invariant.

---

### PHN-3 — Feature B: a text message gets a play button that reads it to the room.

| Field | Value |
|---|---|
| Status | ✅ [#598](https://github.com/mmackelprang/RTest/pull/598) |
| Plan | [`PHN-3-the-sms-speak-button.md`](../design/plans/PHN-3-the-sms-speak-button.md) |
| Spec / handoff | [handoff §B `:297-430` + §Cross-1…5 `:79-181`](../design-handoffs/HANDOFF-phone-console-audio-and-canned-replies.md) · [ADR-029](../../docs/decisions/2026-08-03-gv-audio-through-engine.md) §4.2 / §9 (the amendment) |
| Depends on | **`O6`** ✅ — `PHN-1a`…`PHN-1f` and `PHN-2` [#566](https://github.com/mmackelprang/RTest/pull/566) |
| Branch | `feat/phn-3-speak-a-text` |

**Detail: [`queue/PHN-3.md`](PHN-3.md).**

Shipped 2026-09-07. **The eighth and last PR of the ADR-029 arc.** `GvSpeechText.ForMessage` (the
eight content rules), `EventPlaybackApiService.StartSpeechAsync`, the 44px gutter button and its
`Mine`-gated state machine, the handoff's §Ph CSS verbatim, and a kind-aware topbar chip that reads
*"Reading a message from…"*. Not gated by `SendEnabled` or repliability — `D31` strengthens this row
rather than touching it.

**Three HIGH findings before merge, and the most valuable one came from UAT rather than review.**
(1) The Stop button *restarted* the reading: the stop arm cleared `_playbackId` before awaiting the
DELETE, so a second tap fell through to the start arm — measured `Deletes == 1, Posts == 2`. The
handle is now retained and the button rests on the server's broadcast. (2) An emoji in a contact name
was spoken aloud, because the lead-in was concatenated *after* `StripEmoji` ran. (3) **A synthesis
failure was completely silent** — the common failure is asynchronous (202, then a `Failed`
broadcast), and `OnSpeakFailed` fired only on the rare synchronous refusal, so the user was told
nothing. Handoff §B4 specifies a toast there; the plan's Task 3 sketch had no `Failed` handling
either, so this was a **plan gap**, not an implementation slip.

⚠ **The plan's own headline mutation was vacuous.** `C-109`'s test fixture —
`"77971 is your Facebook confirmation code"` — is a **five**-digit code, so the prescribed loosening
to `^\+?\d{7,15}\s+` cannot match it on length, and the row's single most important test would have
passed against the broken guard. A seven-digit fixture was added; it is what actually pins the rule.
**The lesson generalises past this row: a mutation named in a plan is a hypothesis, not a result.**

⚠ **Also found: `PhoneTextsPanel`'s `@foreach` had no `@key`.** Inert until this row, because
`MessageBubble` was a pure function of its parameters; `_playbackId` made it identity-bearing, and
the list is not append-only. Anything that renders per-instance state into a re-sortable list wants
the same audit.

⚠ **UAT could not reach audio.** No TTS credentials off-box, so `Playing`, the cyan speaking border,
the chip, one-voice-at-a-time and mid-speech re-attach were never observed live — they are covered by
bUnit tests driving the snapshot directly. Handoff items 17 and 20 (an opinion on the voice; a digit
run intelligible at kiosk distance) are inherently on-box and **remain open**. The appliance was
deliberately left untouched.

---

### TEST-2 — Close the deferred-capture branch-dispatch coverage gap left by PR #469. The harness it waited for was never needed.

| Field | Value |
|---|---|
| Status | ✅ [#614](https://github.com/mmackelprang/RTest/pull/614) |
| Plan | [`TEST-2-the-seam-convention-and-the-half-reachable-gap.md`](../design/plans/TEST-2-the-seam-convention-and-the-half-reachable-gap.md) |
| Spec / handoff | _no spec doc — the diagnosis was in the row_ · #469 (the seam) · #468 (`8b1ce0a`, the two Cast seams) |
| Depends on | — |
| Branch | `test/bt-capture-branch-dispatch-coverage` |

**Detail: [`queue/TEST-2.md`](TEST-2.md)** — which carries a correction block, because **this
row's central premise was false.**

Shipped 2026-09-08. The feasibility question the row asked is answered **NO** — a native
`AudioEngine` cannot be built on this CI. **But it was the wrong question.** `SoundComponent` and
`AudioCaptureDevice` are both abstract and their constructors *store* the engine reference without
dereferencing it, so Moq subclasses either with `null!` — which the suite had been doing for
`SoundComponent`, in CI, since before the row was filed. So the row closed by **building** the
coverage: two of the three `capture is …` dispatch pairs — and all three
`ApplyDeferredCaptureState` call sites — driven through the real path by raising
`IBluetoothService.DeviceConnected`, the Kind-D seam `ApplyDeferredCaptureState` **retired**
(`internal` → `private`) rather than labelled, and the convention written anyway as
`design/TESTING.md` § *Test Seams* + `ADR-030` for the two Cast seams that remain justified.
`TestSeamLabelLintTests` enforces the label with a positive control.

⚠ **Three of the row's own claims did not survive checking**, all recorded in the dossier: the native-engine
premise (false); *"none is covered end-to-end"* (`:159`/`:166` was already covered, proven by mutation);
and *"four seams"* (three — the fourth is only in `AUD-5`'s plan). The doc comment the row cited as its
**authority** was itself over-claiming — `CLAUDE.md` § *Pre-Merge Review*'s named failure mode, with a
queue row as the victim rather than a code change, now its fourth worked example.

⭐ **The §4.1 falsification gate ran, and the plan's prescribed form of it was vacuous.** The plan said
to *swap* the two dispatch arms; `AudioCaptureDevice` and `SoundComponent` are disjoint types
(`IsAssignableFrom` false both ways, verified by reflection), so reordering two mutually exclusive `is`
tests is a no-op that would have certified the tests without testing them. Replaced with arm-disabling:
four mutations across the **two covered** dispatch sites (all four arms), each producing a **disjoint,
correctly-attributed** failure set, each reverted. That is what shows the tests discriminate the arms
rather than merely executing them.

⚠ **The third `capture is …` pair, `TryReacquireCaptureAsync` (`:687`/`:692`), is NOT covered** — the
plan says so deliberately (§6.1: reachable only from a 10 s retry loop, and with `_playbackService`
null neither arm has an observable consequence to assert). It is recorded, not closed. ⚠ **An earlier
draft of this entry, the ADR and the dossier all said "all three dispatch sites covered", merging the
three `ApplyDeferredCaptureState` call sites (all covered) with the three `capture is …` pairs (two
covered).** Caught in pre-merge review — on the row whose entire subject is claims that outrun the code.

⚠ **The row sat open four weeks (filed 2026-08-10), not thirteen months.** The plan still carries the
old figure — Planner's artifact, not corrected by this row.

✅ **`AUD-3` residue (c) DISCHARGED** — labelled per ADR-030, and the third seam retired outright.
⚠ **(a) and (b) remain open.** ⭐ **Creates one obligation on `AUD-5`:** its
`CastStatusReadOverrideForTests` must carry the kind-C label and join the lint's control list.

⚠ **No live Kind-D seam remains in the tree**, so the lint's `kind D` branch is exercised by nothing in
`src/` — verified by planting one temporarily. Green does not cover it.

---


### UI-7 — The multicast-await shape survives in ~17 more places. The row called the worst of them dormant; it was live.

| Field | Value |
|---|---|
| Status | ✅ [#620](https://github.com/mmackelprang/RTest/pull/620) |
| Plan | [`UI-7-close-the-multicast-await-class.md`](../design/plans/UI-7-close-the-multicast-await-class.md) |
| Spec / handoff | _no spec doc — the diagnosis was in the row_ · [#596](https://github.com/mmackelprang/RTest/pull/596) (`UI-6`, the shipped implementation this copies) |
| Depends on | — |
| Branch | `fix/ui-7-close-the-multicast-await-class` |

**Detail: [`queue/UI-7.md`](UI-7.md)** — which carries the owner decision of 2026-09-08 and the
census that forced it, because **this row's central premise was false.**

Merged 2026-09-08. ⚠ **Merged, not shipped** — the appliance was deployed to `e740b94` earlier the
same day and this row is not in that build; its live check is deferred and was not performed.

**What the row asked for could not be built.** It called the defect *dormant* on the grounds that
`AudioStateStore` is `AudioStateHubService`'s only subscriber. A census, confirmed three times
independently, found **ten production subscriber types** — the store, `EncoderHudService`, and eight
rendered components — on a service registered `AddSingleton` whose component subscribers register
**per circuit**. Two open browsers is nine handlers on `NowPlayingChanged`. Twelve of the fourteen
events have a subscriber that is not the store; the store does not subscribe to two of them at all.
**So the bug was live, and this class carried the worst exposure in the tree**, not the least.

Both proposed enforcement mechanisms fail on contact with that: a guard throwing on the second
registration throws inside `MainLayout.OnInitializedAsync` on the first circuit — ⚠ **with every
deploy gate still green**, because a circuit that connects and *then* faults has still established a
connection — and a plain single delegate is worse, silently *replacing* the first subscriber. The
owner substituted **one mandatory fan-out seam plus the lint**, and that is what shipped: all **15**
raise sites (not 14 — `SourceChanged` is raised twice) through two `NotifyAsync` helpers that walk
`GetInvocationList()`, await each subscriber and catch per subscriber, with
`AsyncEventFanOutLintTests` making the seam mandatory so raise site 16 cannot reintroduce the shape.

⭐ **The test harness contained the defect under test, and that is the reusable lesson** (`C-213`).
Twelve sites across five test files fired hub events with `await del.Invoke(dto)` on a reflected
backing field — correct at one subscriber, awaiting only the last at two. **A naive multi-subscriber
test would have passed against a completely unfixed implementation.** The harness was repaired
(`HubEventFire`) *before* the assertion depending on it was written, and the headline tests drive the
real production method so they cannot rest on the repair. Shown RED against the unfixed code first —
4 failed / 3 passed, the four being exactly the discriminating ones — then 7/7 green.

⭐ **And the plan's own headline test design would not have discriminated.** §4.1 specified three
subscribers each completing after `await Task.Yield()`. `UI-6`'s `AudioStateStoreNotifyTests` already
records why that fails: on unfixed code the discarded continuations usually complete anyway, so such
a test *"would have passed against the bug most of the time"*. The gate pattern was used instead.
**That is the sixth instrument-of-this-family failure in three days**, and the first where the
vacuous instrument was specified by the plan being executed.

Two further corrections to the plan, both measured rather than argued: the lint's predicted 17
violations first came out as **18**, the extra being a `///` comment correctly *describing* another
class's defect — fixed by blanking comments and strings rather than by exempting the file, because a
lint whose first casualty is the documentation of the defect it forbids is worse than no lint; and
the direct-call arm the plan expected to false-positive produced **zero** hits and was kept.

⛔ Excluded deliberately: `PhoneUnreadState` (`event Action<int>`, void-returning — not this defect,
and `ConsolePlaybackState.cs:44-46` already said so); `SystemConfigPage.razor`'s per-navigation
handler leak (`UI-9`); deleting the dead `ConfigChanged` event. All filed in `design/FUTURE-WORK.md`.
⚠ **The severities in the row's own table are inverted:** the two sites it called singletons are
`AddScoped` with one subscriber each and were genuinely latent; the one that is genuinely multicast
is not this bug.

---


### UI-9 — Every visit to `/system` permanently leaked three event handlers into a process-lifetime singleton.

| Field | Value |
|---|---|
| Status | ✅ [#628](https://github.com/mmackelprang/RTest/pull/628) |
| Plan | [`UI-9-the-config-page-that-never-unsubscribes.md`](../design/plans/UI-9-the-config-page-that-never-unsubscribes.md) |
| Spec / handoff | _no spec doc — the diagnosis was in the row_ · [ADR-031](../../docs/decisions/DECISION-LOG.md) |
| Depends on | — |
| Branch | `fix/ui-9-config-page-handler-leak` |

**Detail: [`queue/UI-9.md`](UI-9.md)** — which carries the census and the corrected verification.

Merged 2026-09-08. ⚠ **Merged, not shipped** — not confirmed on the appliance.

`SystemConfigPage.razor` subscribed to three `AudioStateHubService` events with anonymous lambdas,
which have no stable reference, so no `-=` could remove them. The hub is `AddSingleton`, so the
handlers outlived every circuit that added them. Fixed with three named methods and three `-=` in
the `Dispose()` the page already had.

⭐ **This closes the class in `Radio.Web`** — `SystemConfigPage` was the only component subscribing
to a singleton service event without a matching `-=`. ⚠ **The row's "the other 22 all unsubscribe
correctly" does NOT reproduce and the number was dropped**: an independent sweep counted 16 other
components plus 3 subscribing services. The substantive claim survived — every other site has a
matching `-=`, the two exceptions being component-owned timers that are stopped and disposed.

⛔ **The row's original verification could not tell the fixed state from the broken one**, and that
is the transferable part. It asked to *render twice and assert the invocation list does not grow* —
which is **RED against correct code**, because two simultaneously-live components legitimately hold
two handler sets. The leak is that disposal does not *shrink* the list, so the shipped assertion is
*render → dispose → back to baseline*. **Measured RED first: 1 handler per event per visit, five
visits leaving five.** Exactly 3 per visit, so the plan's open question about a child component also
subscribing is answered — none does.

⚠ **Three of this row's own inherited citations were stale and are corrected in the dossier**: the
reflection idiom it named (`SleepTests.cs:501-523`) no longer exists — that file is 511 lines and
`UI-7` replaced its raw `GetField` with the shared `HubEventFire` helper — and the claim that *eight
test files use that seam* is now **one**, the helper itself. The new test therefore counts handlers
through `HubEventFire.InvocationListOf<TDelegate>` rather than hand-rolling a thirteenth copy.

---

### GV-12 — The phone surface fetches once per circuit and never again, so a transient outage leaves it dead until a human taps Retry.

| Field | Value |
|---|---|
| Status | ✅ [#631](https://github.com/mmackelprang/RTest/pull/631) |
| Plan | [`GV-12-refetch-on-the-recovery-edge.md`](../design/plans/GV-12-refetch-on-the-recovery-edge.md) |
| Spec / handoff | _no spec doc — confirmed from BOTH ends 2026-09-08_ · [ADR-032](../../docs/decisions/DECISION-LOG.md) |
| Depends on | — _(⛔ NOT `UI-10`, despite the row saying so — see below)_ |
| Branch | `fix/gv-12-refetch-on-recovery-edge` |

**Detail: [`queue/GV-12.md`](GV-12.md)** — which carries the four falsified row premises and
the browser-UAT evidence.

Merged 2026-09-08. ⚠ **Merged, not shipped** — the appliance was 13 PRs behind at merge time and
was deliberately not deployed for this row.

RotaryPhone's GV bridge was dead 14:08–15:31 EDT. After it recovered, `radio-web` made **zero**
further GV calls and the phone surface sat on "Couldn't load…" against a healthy backend until the
owner tapped Retry. Fixed by refetching on the unhealthy→healthy **edge** of the shared GV status
poll, plus an error-gated backstop on the 5 s timer that already existed. No new clock.

⭐ **The reason it is not a mount-path bug is the transferable part: a reconnected Blazor circuit
does not re-mount.** It resumes the same component instances with the same fields;
`OnInitializedAsync` runs once per *circuit*, not per *connection*, which is the whole point of
`DisconnectedCircuitRetentionPeriod`. So reconnection never re-fetches, however clean. **This makes
the refetch trigger the only recovery mechanism, not a backstop on one that usually copes** — and it
means `UI-10` is **not** upstream, reversing the row's own instruction.

⛔ **The status contract the row handed us was right for a BANNER and would have made this fix a
silent no-op.** A recovery edge must be able to *reach* healthy; any permanently-true unhealthy term
pins the state and the edge never fires — shipping green, doing nothing. `cookiesValid` was a
non-nullable `bool` defaulting to `false`, so it was live-pinned. The predicate is now deliberately
asymmetric: **present-and-bad** is unhealthy, **absent** contributes nothing. A banner wants the
opposite and must derive its own (ADR-032).

⚠ **The plan asserted the three new health fields "could not be verified from this tree"; both that
and its fallback reasoning were false, and the evidence was in-repo the whole time**
(`inbound/2026-09-08-rotaryphone-reply.md:87-91`). Because the fields *are* served, the live
predicate includes the 2-minute staleness gate — so `lastApiSuccessAt` can pin the state unhealthy
with no outage at all. **Measured rather than assumed:** it advances on a **60 s** cadence against
that 120 s gate, a 2× margin, now pinned by a test so a cadence change fails loudly.

⭐ **Two HIGH defects were introduced by the first implementation and caught pre-merge**, both from
comments that asserted more than the code did. The backstop gated on `_threadsError` alone, but a
SignalR push does `_threads ??= new()` — so an inbound SMS during an outage left a non-null list
with the flag set, the panel showed content while the backstop called it stuck, fired an unrequested
toast on an unattended kiosk, and then **permanently disarmed itself**. And the unattended refetch
reused `RetryOpenThreadAsync`, performing a **durable mark-read to Google** that clears unread across
the owner's devices for a conversation nobody had looked at — justified by a comment true of the
Retry button and false of a background refresh, inverting a rule stated twenty lines away.

**Verified RED first as its own commit**, then ⭐ **proven in a real browser with a real Blazor
circuit** against a stub serving the outage's verbatim body — RotaryPhone untouched. With the
backstop provably disarmed, thread calls stayed frozen for 46 s with the bridge down and moved
**exactly once, ~6.2 s after restore, with nobody touching the browser**. ⛔ What is still not proven:
that RotaryPhone's real recovery path reports the edge the way the stub does. **The next real outage
is that test** — do not manufacture one.

---



### UI-12 — `RadioStateChanged` had no null guard while its three `Encoder*` siblings did, and the row's reason for not adding one was false.

| Field | Value |
|---|---|
| Status | ✅ [#632](https://github.com/mmackelprang/RTest/pull/632) |
| Plan | [`UI-12-the-null-that-cannot-arrive.md`](../design/plans/UI-12-the-null-that-cannot-arrive.md) |
| Spec / handoff | _no spec doc — filed by the `UI-7` Builder as its `L-8`_ · [ADR-033](../../docs/decisions/DECISION-LOG.md) |
| Depends on | — _(builds on `UI-7`'s fan-out seam, merged)_ |
| Branch | `fix/ui-12-radiostatechanged-guard-shape` |

**Detail: [`queue/UI-12.md`](UI-12.md)** — which carries the correction to the row's own reasoning.

Merged 2026-09-09. ⚠ **Merged, not shipped** — deliberately not deployed, and see below for why that
is not a gap here.

All four events declared `Func<T, Task>` now reject a null payload in one shared, logged helper
**above** the fan-out, and the `_hubConnection.On<T>` type arguments became nullable — the type
finally agreeing with what a JSON deserializer can produce.

⭐ **The rule, and it is derivable from declarations rather than invented: an event declared
`Func<T, Task>` cannot represent null, so a null is a contract violation and must be rejected at the
boundary and logged; an event declared `Func<T?, Task>` treats null as DATA and must pass it
through.** `NowPlayingChanged`, `VolumeChanged` and `EventPlaybackChanged` are the latter — null there
means *"nothing is playing"* — and are untouched (ADR-033).

⛔ **The obvious unification would have caused the defect the row was filed to avoid.** Putting the
check in `NotifyAsync<T>` deletes three copies and silently drops every `NowPlayingChanged(null)`,
stranding the dock on the previous track forever. `T` is erased there and cannot tell a contract
violation from data.

⚠ **The change is UNOBSERVABLE in production and the PR says so plainly.** A null cannot arrive —
`AudioStateHubService` is a non-partial class so the language guarantees one raise site, and all four
server-side senders are provably non-null. **It stays 🔵 P3, and no UAT can demonstrate the guard.**
What justifies guarding anyway is that the payload crosses a process boundary through a JSON
deserializer where nullable annotations are erased: null is unreachable because of `radio-api`'s
current source, **not because the type system enforces it.**

## ⭐ Four premises fell, and the row's own reason was one of them

1. **The row said a guard would drop a broadcast *"the UI handles today."*** It does not: a null
   throws an NRE at `RadioControlPanel.razor:1053` — swallowed per-subscriber since `UI-7` — while
   three other surfaces wipe their cached radio state and repaint. **A swallowed exception plus a
   three-surface wipe is the exact "failure wearing the costume of correct handling" the row invoked
   that principle against.** ⭐ **The conclusion survived; the reason did not.**
2. **The `Encoder*` guards cited as precedent were copy-propagated boilerplate** from `2cc41567`
   (`ENC-9a`) on `VisualizationModeChanged` — an event `01220d0c` has since **deleted**. Decisively,
   `db132192` did the *identical* typing transformation on `RadioStateChanged` and added **no**
   guard. Neither shape was ever reasoned about, so neither could be cited as intent.
3. ⛔ **The plan's control mutation could not pass, and its own `M2` row said why.** `M4` restores the
   pre-`UI-12` inline guard and claims *"nothing must fail"* — but this row deliberately **adds**
   audible rejection, which the Encoder tests pin. **Measured: `M4` fails 3.** ⭐ **A control must
   hold the BEHAVIOUR fixed and vary only the SHAPE; `M4` varied both. A control that cannot pass is
   not a control, it is a second mutation.** The corrected control `M4b` — inline guard *plus* inline
   log, no shared helper at all — is **8/8 green**, which is the real demonstration that the tests
   pin behaviour rather than the refactor. ⭐ And `M4a`'s failures are themselves the evidence: **all
   three are the log assertion, not one is the dispatch assertion.**
4. **The plan's *"every fixture uses `OfflineHubTransport`"* is false.**
   `EncoderHudServiceTests.cs:473-481` builds the service from a bare `ServiceCollection` with no
   transport registered, so `transport` defaults to `null`. The conclusion survives — that fixture
   never *starts* the connection — but the shipped comment uses the narrower verified form: every
   fixture that **starts** this service runs it over `OfflineHubTransport`.

⚠ **Also corrected: the plan's warning-count gate.** `grep -cE "warning"` returns **94**, not 47,
because MSBuild emits each warning once per project-graph pass. Read the `Warning(s)` summary line
instead. The same defect is in `OPS-2`'s variant at `:536`, measured.

## Pre-merge review: no HIGH, and every one of the seven findings was in a COMMENT

That is the transferable part. The control flow was right first time; **the defects were all in
prose asserting more than the code does** — this repo's signature failure mode, and the reason
`CLAUDE.md` § *Pre-Merge Review* exists.

⭐ **The sharpest: the seam's own justification claimed *"a test holding an `AudioStateHubService`
cannot make `RadioStateChanged` fire"* — and `RadioControlPanelBandSyncTests.cs:167-173` does exactly
that, green, today.** That is `CLAUDE.md` item 4 verbatim, the shape that left `TEST-2` open for four
weeks waiting on a harness nobody needed. ⚠ **And it arrived inside a correction**: the implementer
had already fixed an over-attribution on that comment and carried a false claim across the split.
**Reviewing a correction for plausibility is not the same as checking it against the code.**

Also fixed: a counterfactual written in the past indicative (*"a null reached … and threw"*)
contradicting the paragraph four lines below it; a *"sole server-side sender"* citation covering one
of the four events the helper serves; a *"cannot occur"* claim inherited for the Encoders rather than
established; and a claim that `VolumeChanged(null)` means "an absent snapshot" when
`NowPlayingPanel.razor:617-631` treats it as a **REST re-fetch trigger** — right conclusion, false
reason, for the second time in one row.

⚠ **The rejection warning is now throttled per event name.** It sat on a path documented at **up to
20 Hz**, logging into a `Radio.Web` Console sink with no level restriction, on a box where log volume
correlates with **audible audio distortion**. Either the null cannot occur — so the log is free — or
it can, and then it can occur at 20 Hz forever. ⚠ The throttle is **instance-scoped, not static**:
two tests reject a null `RadioStateChanged`, and a static one would suppress whichever ran second and
fail on execution order alone.

## Deferred, deliberately, as `UI-14`

⭐ **`UI-12` built the test seam for the four events where a regression is UNOBSERVABLE and left the
three where it is USER-VISIBLE ungated.** The *realistic* form of the forbidden refactor — keeping
the helper *and* adding a "defensive" null check in `NotifyAsync<T>` — **passes the entire suite**
while silently dropping every `NowPlayingChanged(null)`. The naive form fails 4 tests, **so the gate
looks real and is not.** Filed rather than folded in, because it is a scope extension and not a
defect in what shipped.

### UI-14 — The three hub events where a dropped null is user-visible had no test seam, and the refactor that would break them passed the entire suite.

| Field | Value |
|---|---|
| Status | ✅ [#633](https://github.com/mmackelprang/RTest/pull/633) |
| Plan | [`UI-14-the-null-that-must-arrive.md`](../design/plans/UI-14-the-null-that-must-arrive.md) |
| Spec / handoff | _no spec doc — filed by the `UI-12` Builder as its review finding `M6`_ · [ADR-033](../../docs/decisions/DECISION-LOG.md) (amended) |
| Depends on | — _(no row dependency; builds on `UI-12`'s seam, merged)_ |
| Branch | `fix/ui-14-nullable-hub-event-seam` |

**Detail: [`queue/UI-14.md`](UI-14.md)** — which carries the measured mutation matrix and the six
premises this cycle falsified.

Merged 2026-09-09. ⚠ **Merged, not shipped** — deliberately not deployed, as `UI-12` was not.

⭐ **`M0` is the deliverable, and it is a measurement rather than a claim.** The *realistic* forbidden
refactor — keep `AcceptPayload` **and** add a "defensive" `if (arg is null) return;` to
`NotifyAsync<T>` — applied to the tree **before** the fix was **green across the whole solution**
(`Radio.Web.Tests` 1,172/1,172) while silently dropping every `NowPlayingChanged(null)`. The *naive*
form fails only 4. **So the existing gate looked real and was not.** `M1`, the identical mutation
after, is RED on exactly the three new tests — the before/after RED demonstration `UI-12` could not
produce. `M7`, a shape-only control with the fan-out lint run under it, is 100% green.

⛔ **Six premises fell, including this row's own load-bearing claim.** The PERMANENCE argument said
*"once `_lastNowPlaying` records the silence… never re-sent"* — refuted by the function it cited:
`_lastNowPlaying` cannot hold a null, and `HasNowPlayingChanged` returns `true` unconditionally when
either side is null, so a cached null would re-broadcast on the next 500 ms poll. The real mechanism
is that the **server** caches a non-null snapshot while the **client** drops a null off the wire.
⭐ **Right conclusion, wrong reason — the third row running.** Also false: that
`AudioStateUpdateService` "only broadcasts on a change" (`EventPlaybackChanged` has no comparison at
all); that `UI-12` made `AudioStateHubServiceTests.cs:148-158` false (it never touched that event, and
the comment's `HubConnection`-handler-table claim is still true — **this** row falsifies it, by a
different route); `SeedEventPlaybackAsync`, a member the plan invented; the census's own
`Assert.Equal` carrying a remedy message it cannot carry; and *"a value type cannot be null"*, which
would have let a `Func<TimeSpan?, Task>` land ungated.

⚠ **Two of the plan's mutations do not compile as written** (`CS8620`; `CS0067`) — reported as
measured rather than adjusted to fit. `M5`'s is instructive: for that defect the **compiler** is the
gate, before any test.

---

### UI-13 — A failed broadcast still advances the change-detection cache — except the broadcast cannot fail, so the row's deliverable is the precondition.

| Field | Value |
|---|---|
| Status | ✅ [#634](https://github.com/mmackelprang/RTest/pull/634) |
| Plan | [`UI-13-the-cache-advance-that-only-shutdown-can-reach.md`](../design/plans/UI-13-the-cache-advance-that-only-shutdown-can-reach.md) |
| Spec / handoff | _no spec doc — filed by the `UI-12` Planner while enumerating senders_ · [ADR-034](../../docs/decisions/DECISION-LOG.md) |
| Depends on | — _(no row dependency)_ |
| Branch | `fix/ui-13-cache-advance-before-send` |

**Detail: [`queue/UI-13.md`](UI-13.md)** — which carries the verbatim RED measurement, the full
mutation matrix, and the premises this cycle falsified.

Merged 2026-09-09. ⚠ **Merged, not shipped** — deliberately not deployed, as `UI-12` and `UI-14` were
not.

⛔ **The row's headline was FALSE and was falsified during planning, not during the build.**
`SendAsync` cannot throw on a failed broadcast: `HubConnectionContext.cs:361` catches everything that
is not a cancellation of the caller's own token, aborts the **connection**, and returns a
**successful** `FlushResult` — 129 consecutive sends to a hard-killed socket faulted none. Only
cancellation escapes, that token is always `ExecuteAsync`'s `stoppingToken`, and `ExecuteAsync`
catches exactly that as normal shutdown and breaks. **The stranded cache dies with the process.**

⭐ **So the deliverable is the written-down precondition, not the fix** — recorded in the code above
the cache-field block, in [ADR-034](../../docs/decisions/DECISION-LOG.md), and in the test file's remarks. A
backplane, or any call site passing a different token, makes the defect live **and silent**.

⭐ **RED was 6 failed / 2 passed**, every one on `Expected: 2 / Actual: 1` — the defect stated
numerically. `M1'`, six independent per-site reverts, each failed **exactly** its own test, which is
what proves *"fix the shape, not the instance"* rather than asserting it. `C1` (assignment below the
log line) stayed **8/8 green**, so the tests pin behaviour, not line position.

⛔ **`M3` as planned CANNOT BE RUN** — deleting an assignment is `CS0649` plus warnings-as-errors, so
the **compiler** is the gate before any test. Same shape as `UI-14`'s two non-compiling mutations, one
cycle later. `M3'` (assign `null`) was run instead.

⭐ **The pre-merge review found a MEASURED four-site test gap, and it is the sharpest thing in the
cycle.** One regression guard covered `CheckVolumeAsync` alone; mutating `_lastPlaybackState` to
`null` left **all 8 tests green** while re-broadcasting an unchanged state twice a second forever.
Four more per-site guards added, each verified to fail on exactly its own mutation. ⚠ **A site's
cancellation test structurally cannot detect a never-advanced cache** — it only invokes twice.

⛔ **The precondition comment invalidated its own line citation in the commit that wrote it** (`:196`
→ `:223`, moved by its own 27-line insertion), and **"records *the clients have this* as a fact before
it is one" was refuted by the evidence eleven lines below it** — a completed `SendAsync` is not proof
of delivery. Both fixed. ⛔ **"The eight `async void` handlers" is nine**, traceable to an in-tree
comment that correctly says *"eight siblings"* being read as the total.

**`_lastQueue` was DELETED, not moved** — against the plan, which said file it separately (now struck
in three places). `d465cdd2` deleted its only reader in the same commit that orphaned the write, so it
is a completed-refactor leftover rather than a half-finished feature. ⛔ **Do not file the follow-up
row; the work is done.**

⭐ **Filed `UI-15` out of the review's `L5` — and unlike this row, it is a LIVE defect.**
`CheckSourceChangedAsync` treats `null` as both "never observed" and "no source", so every
`null → non-null` transition is suppressed as a first poll and a real source change is never
broadcast, with nothing logged.

---

### KIOSK-3 — The desktop launcher's VOICE row read a field RotaryPhone was about to delete, and our own "zero consumers" grep was scoped to the wrong half of the repo.

| Field | Value |
|---|---|
| Status | ✅ [#635](https://github.com/mmackelprang/RTest/pull/635) |
| Plan | _no plan doc — the row's dossier carried the whole brief_ · [ADR-035](../../docs/decisions/DECISION-LOG.md) |
| Spec / handoff | [`HANDOFF-kiosk-desktop-launcher.md` §5.3](../design-handoffs/HANDOFF-kiosk-desktop-launcher.md) — **superseded by this row**, banner added, historical text left intact |
| Depends on | — _(no row dependency to build. ⛔ Had to LAND BEFORE RotaryPhone's #79.)_ |
| Branch | `fix/kiosk-3-launcher-honest-voice-predicate` |

**Detail: [`queue/KIOSK-3.md`](KIOSK-3.md)** — which carries the defect, the sequencing decision, and the reason the field was not simply kept.

Merged 2026-09-09. ⚠ **Merged, not deployed** — deliberately held for the coordinator's coordinated two-service deploy.

⛔ **`setup-kiosk.sh` MUST re-run for this to reach the box, and that is not what a deploy does.** Verified rather than inferred: `/usr/local/bin/radio-console-open` was dated **Aug 18 21:55**, untouched by every deploy since `KIOSK-2`, and still contained `psidtsAgeSeconds`. `Deploy-ToLinux.ps1` only ever *calls* `radio-kiosk-exit`/`radio-kiosk-launch`. **And the box has no checkout of this repo**, so the directory has to be copied over first. Both the blessed and the surgical install paths are in the PR body.

⭐ **The field was dishonest in BOTH directions, which is why keeping it was never on the table.** Present, it reported a dead session as Online — reproduced independently in our own lane at 14:39Z, where the live box served `psidtsAgeSeconds: 34`, deep inside its own "healthy" band, alongside `cookiesValid:false, degraded:true` in the same payload. Absent, the empty-value guard would have pinned VOICE amber on every launch forever.

⛔ **Two RED failures the row did NOT predict, and both were pre-existing with the field still present:** `available:false` and `available` absent both read **Online**. The old predicate had a silent-Online hole of its own; it simply reached it through a different field than the one the guard was written to cover.

⛔ **Pre-merge review found two HIGHs, and the first is the sharpest thing in the cycle.** The 120 s gate was justified with *"pinned by `MeasuredSixtySecondCadence_StaysHealthy` so a cadence change fails a test"* — **false, and INHERITED verbatim from that test's own `<remarks>` rather than invented here.** The test is a `FakeTimeProvider` plus a literal `AddSeconds(-60)`; it never observes RotaryPhone and pins the *threshold*, not the cadence. Corrected in both places, and the honest statement recorded: **nothing detects a cadence slip**, and a slip past 120 s reproduces this row's defect through another field. ⭐ *A reason inherited from another file is not thereby verified.*

**HIGH-2:** a pre-1970 timestamp read as "no signal", i.e. Online. `date -d` prints a negative epoch, and the digits-only guard took the leading `-` for a parse failure — routing the most stale reading obtainable onto the healthy arm. `0001-01-01T00:00:00Z` is exactly what .NET's `DateTime.MinValue` serialises to: a bridge that has **never** had a successful call.

⭐ **The asymmetry ADR-032 established is PER-FIELD, not a property of the payload** — caught mid-build by the coordinator, against a corrected upstream contract. `available` is the anchor and must be present-and-true; `psidtsMintedAtUtc` goes the other way again, its `null` meaning UNKNOWN and explicitly not healthy. The first draft of the launcher's comments stated the rule uniformly, which would have reimported the very defect the row removes.

⚠ **ADR-032 forbids reusing `IsHealthy` for a status display without re-deriving it, and the VOICE row IS one.** The exception is now argued on the record rather than assumed: this surface's cry-wolf rule inverts a banner's priorities, its amber is unactionable from a panel with no keyboard, and a term reading absence as ill would pin the row.

⭐ **The lesson that outlives the row: a positive control validates the INSTRUMENT, never the SEARCH SPACE.** We told RotaryPhone three times the field had zero consumers, once citing a positive control as proof of method. The grep worked perfectly and was pointed at `src/`; the consumer was a shell script. **Re-derived here at full scope** — the whole tree minus `*.md`, plus all 28 shell scripts — and after this PR zero live readers remain.
---

### UI-11 — The unmatched `/api/*` path was already a 404. The row's premise was false, and so was the Builder's own correction to it.

| Field | Value |
|---|---|
| Status | ✅ [#637](https://github.com/mmackelprang/RTest/pull/637) |
| Plan | [`UI-11-the-404-that-was-already-a-404.md`](../design/plans/UI-11-the-404-that-was-already-a-404.md) — §6.3 struck mid-cycle and **restored**; the failed strike left visible |
| Spec / handoff | _no spec doc — the dossier carries the defect, the retraction and the owner decision_ |
| Depends on | — _(no row dependency)_ |
| Branch | `fix/ui-11-the-404-that-was-already-a-404` |

**Detail: [`queue/UI-11.md`](UI-11.md)** — the retraction, the measured RED/GREEN split, the mutation table, and all four false claims.

Merged 2026-09-09. ⚠ **Merged, not deployed** — deliberately out of scope for the cycle.

⛔ **THE ROW'S HEADLINE WAS FALSE, AND SO WAS THE PLAN'S — but the row still had something in it.** `Radio.Web` has **no SPA fallback and never had one**: zero hits for `MapFallback`/`UseSpa`/`UseStatusCodePages*` in `src/`, `git log -S "MapFallback" --all -- src/` **0 commits**, no `index.html`, twelve plain `@page` routes and no catch-all. The `200`-with-`index.html` symptom came from **RotaryPhone's `:5004`** — and **our own [archive line 99](BUILDER_QUEUE_ARCHIVE.md) said so the whole time** (*"falling through to **their** SPA fallback"*), as did their *"in our own house"*. ⭐ **A misattribution surviving two hops: they said "your trap", we recorded "ours", and neither side re-derived which server sent the bytes.** What survived re-scoping is that our 404 was **correct by accident of the hosting model, unpinned, and bodyless** — zero bytes and no `Content-Type` on a two-service box where both services expose `/api/*`, which is what cost the other repo a probe.

⭐ **THE PLAN'S ONE UNMEASURED ASSUMPTION WAS MEASURED AND HELD — 18 passed / 2 failed**, exactly as predicted, so the plan's *stop-and-re-plan* condition did not fire. Two refinements: the RED reason is **one assertion earlier** than predicted (`Content-Type` is `null` outright, so `JsonDocument.Parse("")` is never reached), and **`/Error` renders fine** under `WebApplicationFactory`, so all twelve page routes stayed in the guard.

⛔⛔ **THE SHARPEST THING IN THE CYCLE IS THAT THE BUILDER'S OWN CORRECTION WAS FALSE, AND PRE-MERGE REVIEW CAUGHT IT BEFORE THE PR OPENED.** Mid-cycle the Builder struck the plan's §6.3 (*"a wider pattern is how the console goes black"*) as false on a mutation reading **20/20 green**, and wrote that into **four places** — a test's XML doc, the plan, the dossier and two commit messages. **Re-run over the whole project: 7 failed / 1,197 passed.** All four `StaticAssetPipelineTests` cases go RED, `/css/design-system.css` returning `NotFound`. **§6.3 is TRUE** and the strike was reversed.

⭐ **The mechanism is an asymmetry worth carrying: page routes are endpoints, static files are not.** A real `@page` endpoint *competes* with the fallback and wins — on **precedence first** (a literal beats a catch-all before `Order` is consulted at all), `Order` second. ⚠ **`Order = int.MaxValue` is therefore NOT what protects those routes**, and prose saying so would make an `Order`-only change look safe. **Static files never enter the competition**: the automatic `UseRouting()` precedes all user middleware, so routing selects the fallback, and `StaticFileMiddleware` stands down purely because *some* endpoint was selected. `{**rest}` carries no `:nonfile` constraint — that lives only in `MapFallback`'s **default** pattern. Measured: CSS, JS and the DSEG font. Derived: the Radzen theme, `_framework/blazor.web.js`, and the circuit never starting.

⛔ **The cause was scope, not method — one row after `KIOSK-3` recorded the identical lesson.** The mutation ran under `dotnet test --filter "FullyQualifiedName~ApiNotFoundPipelineTests"` and was reported as *"the entire suite"*. **20 is exactly that one class's case count.** The guard existed the whole time in the same project — in `StaticAssetPipelineTests`, **the very file this row's own Task 1 had moved an hour earlier.** Two earlier mutations had each failed exactly their own test, and that is what made the third feel safe. ⭐ **`KIOSK-3`'s closing sentence, verbatim and re-earned: a positive control validates the INSTRUMENT, never the SEARCH SPACE.**

✅ **One genuine finding survived the retraction**: the `/api/` scope has a **second, independent** reason nobody had written down — **truthfulness**. `/some-typo` is a mistyped *page*, and a wide rule answers it *"No API route on this service matches"*: a well-formed body carrying a wrong answer, the row's own thesis one layer along. Newly pinned by `UnmatchedNonApiPath_DoesNotGetTheApiProblemBody`; `StaticAssetPipelineTests` already pinned availability.

⭐ **`UseStatusCodePages` — §6.1's trap — measured in BOTH directions, and it is why Option B beat Option A.** With the terminal rule present, adding the middleware left the response alone (`application/problem+json`, 24/24 green). With it removed, the same middleware injected `404 text/plain` / `Status Code: 404; Not Found` into a response the API contract owns. `StatusCodePagesMiddleware` fires **only on a response with no body and no content type**, so giving `/api/*` a body forecloses it. Point it at a Razor page — **what the .NET 10 Blazor Web App template ships** — and that becomes `text/html`: the originally-reported bug through the front door, with every pre-`UI-11` test green.

⚠ **Pre-merge review also found the test host had been dialling the live appliance for the whole of `OPS-5` and this row.** `RadioWebFactory` claimed *"hosted services removed so no background poll outlives the test"*; `PhoneHubService`/`GvTrunkHubService` are `AddSingleton` started fire-and-forget **outside** that mechanism, and at their `appsettings` defaults they open real SignalR connections to **`radio:5004`**, retrying 10/30/60 s for the host's lifetime. Both endpoints now point at `127.0.0.1:1`. **A comment gave a reason a thing was safe, and the reason was the thing that failed** — `CLAUDE.md` § *Pre-Merge Review* verbatim.

⚠ **`git log -S "MapFallback" -- src/` is falsified by the commit that writes it** — empty on `main`, one hit after. Corrected in four places to *"was empty before this commit"*. **A citation can be true when written and false when merged.**

⭐ **Verification that earned its place, twice.** The wire check caught what the assertion could not: `Content-Type` carries **no `charset`**, and `.MediaType` strips parameters, so a `; charset=utf-8` would have passed silently. And the `PHN-5` no-logging claim was **falsified rather than trusted** — four requests carrying a phone number and a token produced **zero** log lines.

✅ **`Radio.API` checked and unaffected** — no static files, no fallback, and already regression-locked at `ApiTests.cs:32-43`. **Both services checked; there are exactly two.** Outbound correction sent to RotaryPhone: **we did not have the hole we asked them to mirror**; their fix stands, only the ownership was wrong.

⚠ **`llm-review` and `build` both PASSED (2m49s / 1m32s)** — no self-hosted-runner stall this cycle, twice in a row.

### AUD-12 — The Bluetooth source stalled at `Ready` while the audio kept playing, so fingerprinting was gated off and the album art never resolved.

| Field | Value |
|---|---|
| Status | ✅ [#623](https://github.com/mmackelprang/RTest/pull/623) |
| Plan | [`AUD-12-the-source-that-stalled-at-ready.md`](../design/plans/AUD-12-the-source-that-stalled-at-ready.md) — written against `066a0d5c`, **repaired 2026-09-08** against `c9ebd824` after `TEST-2` ([#614](https://github.com/mmackelprang/RTest/pull/614)) invalidated three of its anchors |
| Spec / handoff | _no spec doc — observed live on `radio` 2026-09-06; the log evidence is in the dossier_ |
| Depends on | — _(no row dependency)_ |
| Branch | `fix/aud-12-bt-source-stalled-at-ready` |

**Detail: [`queue/AUD-12.md`](AUD-12.md)** — the three scope questions answered, the owner decision, and the four-way UAT vacuity table.

Merged 2026-09-09, on the owner's explicit authorisation. ⚠ **Merged, not deployed.**

⛔⛔ **THE UAT IS DEFERRED, NOT DISCHARGED, AND NO PHONE WAS EVER TOUCHED.** The row's own Verification section requires the box: play over BT, confirm `isPlaying: true`, confirm a `SongRec recognized` line inside ~15 s, then **pause and resume** and confirm all three still hold — the stall appeared *after* a pause/resume cycle, so a test that never pauses passes on a broken build. **None of that was run.** The owner authorised the merge with that gate outstanding; the authorisation moves the gate, it does not discharge it. **`design/plans/AUD-12-...md` §5 carries the exact steps and must still be run on the box.** ⚠ Read its four-way vacuity table first — **three of the four make the UAT lie in the dangerous direction** (`AUD-10` lets a broken build pass; `AUD-18` makes a correct build fail; `AUD-1` disqualifies album art as a criterion; and the UAT's own step 4 **clears the stall by pressing the transport button**, `AudioSourceBase.cs:96` writing `Playing` unconditionally).

⭐ **THE MERGE WAS A RE-GATE, NOT A CONFLICT RESOLUTION, AND THAT IS THE POINT.** The PR's original gates were green against a `main` **33 commits** older. Integrated by **merge rather than rebase** — one conflict resolution instead of seven, no force-push onto a `git push` that lies (`CLAUDE.md` § *`git push` fails over HTTP/2*), and the PR body's four evidence shas stay resolvable. **Exactly one conflict:** `docs/BUILDER_QUEUE.md`'s banner line, both sides having rewritten it wholesale; resolved to `main`'s side, because the branch's version led with *"`AUD-12` … will STAY 🚧: the PR is open and deliberately unmerged"* — a claim the owner's authorisation had falsified.

⭐ **The re-gate measured `main` FIRST, and that is what made the result attributable.** `main` @ `17e56719`: **47 warnings / 0 errors**, **3,854 passed / 4 failed**. Merged branch: **47 warnings / 0 errors**, **3,864 passed / 4 failed** — the *same four* `SrcVariableResamplerTests` by name, and **+10 passing cases**, which is exactly the row's **eight** new test methods — six `[Fact]` plus two two-case `[Theory]` — counted as cases. **Zero regressions, and per-project equality everywhere else** (Core 157, API 440, Web 1204, Web.E2E 28, Fingerprinting 102, IntegrationTests 31 — all identical before and after). Without the `main` baseline the +10 and the 4 would both have been unattributable.

⭐ **Two falsifying mutations re-run in the MERGED tree, at WHOLE-PROJECT scope.** `M1` (drop the `TryPromoteToPlayingFromLastAvrcpStatus()` call from `ApplyDeferredCaptureState`): **7 failed of 1,556** — the four known plus exactly `PromotedSource_KeepsAudioTapActive` and both `StalledAtReady_…` theory cases. `M8` (remove the owner-decision clear in `OnDeviceDisconnected`): **5 failed of 1,556** — the four known plus exactly `DeferredCapture_AfterDisconnect_DoesNotPromoteOnStaleAvrcpStatus`. ⛔ **Neither was run under `--filter`**, deliberately: `UI-11` and `KIOSK-3` each lost a cycle to a filtered mutation reported as *"the entire suite"*. **A positive control validates the INSTRUMENT, never the SEARCH SPACE** — so the scope is stated with the number.

✅ **The adjacency the re-gate existed to check came back clean, and the negative result is worth recording.** `UI-13` moved `AudioStateUpdateService`'s change-detection cache advance below the send at six sites; `UI-12`/`UI-14` changed `AudioStateHubService`'s null gating and event dispatch; `UI-11` changed `Radio.Web`'s 404 handling and `RadioWebFactory`. **`main` touched `BluetoothAudioSource.cs` not at all**, so there was no textual conflict — and a compiling merge proves nothing about behaviour, which is why the interaction was checked rather than assumed. `UI-13`'s reordering is orthogonal: it changes *when the cache advances*, never *whether a change is detected*, so `AUD-12`'s new `Ready → Playing` transitions broadcast identically. `UI-13`'s own new comment names *"the AUD-12 / GV-12 failure family"* — the two rows met on the same panel-goes-quiet symptom and did not collide.

⛔⛔ **`AUD-12` IS A COLLIDING ID, AND THIS ARCHIVE ENTRY IS EXACTLY WHERE THAT BECOMES DANGEROUS.** `docs/HANDOFF-GA-PUNCH-LIST.md:1060` carries its **own** `AUD-12` — **"PipeWire event subscription in place of polling"**, plan `pw-event-subscription` (2026-05-22), unqueued, 2–3 d, and **still open**. It is a different work item entirely, and it is also named in that file's P1 roll-up (`:1365`) and its plan-traceability table (`:1431`). **So "`AUD-12` ✅ shipped" is true of this row and false of that one.** ⚠ **The collision is not isolated — the two numbering schemes diverged from `AUD-10` onward:** punch-list `AUD-10` is *BT disconnect-reason surfacing* while queue `AUD-10` is *pausing destroys the A2DP transport*; punch-list `AUD-11` is *BT codec observability* while queue `AUD-11` is *the capture that recorded the wrong jack*. `AUD-1`/`AUD-2`/`AUD-4`/`AUD-5` still agree across both files. **Three colliding ids, all minted into the queue 2026-09-05/06 against punch-list entries dated 2026-05-22. Planner to reconcile; nothing was renumbered here** — a Builder renumbering another document's ids is how two records drift apart for good.

⛔ **This PR's own body claimed the opposite and was wrong.** Its Docs Impact read *"`docs/HANDOFF-GA-PUNCH-LIST.md` — nothing; `AUD-12` was minted straight into the queue and **has no punch-list row**."* The conclusion was right — this row needs no punch-list edit — but **the stated reason is refuted by one grep**, and it is wrong in the direction that hides the collision from the next reader. Corrected in the body before merge. ⭐ *A claim can reach the right answer and still be the thing that misleads.*

⚠ **Three claims in the row's own dossier were found false and corrected**, all of them restating things this PR's *earlier* review had already fixed in the code — the correction had landed in the comment and not in the prose beside it. (1) *"The only exit is an AVRCP edge"* — `AudioSourceBase` leaves `Ready` at `:96` (`PlayAsync`, unconditional), `:127` (`StopAsync`) and `:139` (`DisposeAsync`); what is true is that none fires *on its own*. (2) *"BlueZ emits `PropertiesChanged` only on change, so no edge is coming"* — a **fresh** `AttachMediaPlayerAsync` re-reads `Status` and does raise one; the silence belongs to a **re-attach** at the same object path hitting the dedup, i.e. `C-174`/`AUD-14`. (3) *"`AudioController.cs:576` is a pure projection of `primarySource.State == Playing`"* — the line is `:575`, and it is a **conjunction**, `_audioEngine.State == AudioEngineState.Running && primarySource.State == AudioSourceState.Playing`. The conclusion (`isPlaying:false` is this defect, not a second mapping bug) survives all three; **the reasons did not.**

⚠ **A SECOND adversarial review was run AFTER the merge, on the resolved diff — no HIGH, and every finding was in a COMMENT.** Fixed in `66b60d5e`, **comments and docs only: zero executable lines changed in `src/` or `tests/`**, verified by filtering the diff for non-comment lines and getting an empty result. ⛔ ***"`Stopped` has TWO provenances" was a false census — there are THREE.*** `AudioSourceBase.StopAsync` — the user or a caller stopping the source — was never named; the guard does refuse it, but **for a reason the comment never gave** (`StopCoreAsync` nulls `_captureDevice`, `_playbackId` and `SoundComponent` before the base class assigns `Stopped`). ⭐ *A comment that says "TWO" is a claim about the whole program, not about the two it names.* ⛔ **The single new line citation this branch added had ALREADY ROTTED before it merged** — `:184`, correct against `c9ebd824`, pushed down by **this row's own +60-line field remark**; re-pointed by method and comment text, because this file's citations have now been invalidated **twice by this row's own diff**. ⛔ **The `volatile` remark narrated an interleaving that its own stated guarantee makes impossible** — the field is written *before* the switch, so a discarded `Paused` cannot leave a stale `true`, and a volatile read after a completed volatile write cannot return the old value (which the same comment asserts three lines above). The hazard is the helper's own read-then-act; same net result, same *recorded-not-fixed* decision, **but the mechanism is the claim**.

⚠ **One MEDIUM was deliberately SCOPED rather than fixed, and the reasoning is the record.** Clearing `_avrcpReportsPlaying` before the first `await` guarantees the clear **runs**; it does not guarantee the bit **stays** clear. `OnDeviceDisconnected` is `async void` on a D-Bus thread and awaits before assigning `Stopped`, so a late `PlaybackStatusChanged(Playing)` re-arms it and nothing clears it again — the outcome the owner decision exists to prevent. **Not fixed here for two reasons:** those late edges are reachable *only* through `C-174`'s stale-watcher leak, so **the window is `AUD-14`'s to close**; and a second clear is a change to the live audio path that this row **still cannot UAT**, and would trade away the throw-robustness the placement was chosen for. ✅ Also recorded, not fixed: `TryPromoteToPlayingFromLastAvrcpStatus` can promote with no capture path from `InitializeAsync`'s no-device branch — **not a regression**, the deleted inline catch-up had the identical hole.

⚠ **Pre-existing citation rot this merge INHERITS and deliberately did not repair**, so the diff stayed confined to one production file: `BluetoothAudioSourceTests`' `TEST-2`-era citations at `:914`/`:1087`/`:1160`, and `AudioStateHubService`'s `AcceptPayload` remarks citing six `AudioStateUpdateService` locations that `UI-13` invalidated by +48 lines. **Both arrived from `main`. Planner to file.**

⚠ **CI `build` and `llm-review` were both still `queued` on the self-hosted `appserver` runner at merge time and were not waited on** — `main` protection is off and the local gates are the merge-blocking truth (`CLAUDE.md` § *The merge gate*). GitGuardian passed.



---

### UI-8 — Two glow tokens were consumed and never declared, and the owner chose to delete the references rather than declare them.

| Field | Value |
|---|---|
| Status | ✅ [#640](https://github.com/mmackelprang/RTest/pull/640) |
| Plan | _no plan doc — the owner decision in the dossier is the implementation spec; it names the three lines to delete_ |
| Spec / handoff | [`design-handoffs/UI-8-signal-glow-tokens.md`](../design-handoffs/UI-8-signal-glow-tokens.md) — ⛔ **SUPERSEDED**; it recommended the opposite outcome and now carries a do-not-implement banner |
| Depends on | — _(no row dependency)_ |
| Branch | `fix/ui-8-delete-the-dead-glow-references` |

**Detail: [`queue/UI-8.md`](UI-8.md)** — the design gate, the Designer's overruled case, and the owner decision of 2026-09-09.

⭐ **THE OWNER OVERRULED THE DESIGNER, AND THE DECISION IS STRONGER THAN THE ARGUMENT IT DISPLACED.** `--signal-green-glow` and `--signal-red-glow` were consumed at `:5186`/`:5425` and `:5432` and declared nowhere, so all three `box-shadow`s were invalid at computed-value time and already resolved to `none`. Sighted at the panel in daylight on a blur ladder (`none · 16 · 20 · 24 · 32`, alpha fixed at `0.25`), the owner chose **`none`** — **choosing from months of use what the handoff was reasoning about from a design that never shipped.** The row flipped from *"declare the tokens"* to *"delete the dead references"*, and **neither token was declared.** The Designer's case — that the glow is a functional cue separating the live Answer button from the disabled Hang Up at `Ringing` — is **recorded as outweighed, not refuted**; if that pair ever does prove hard to separate, the fix is **fill or border**.

⭐ **A ZERO-VISUAL-CHANGE ROW IS A GATE-DESIGN PROBLEM, AND THAT IS THE TRANSFERABLE PART.** ⛔ **A test asserting "the glow is absent" proves nothing — it was absent already**, and a UAT claiming to have observed the change would have been false. **The dark-room sitting was cancelled because it had no subject.** The honest gate is **equality**: computed `box-shadow` on all three sites is `none` **both before and after**, measured in Chromium against the real stylesheet at shipping geometry. ⭐ **The instrument was validated before the result was believed** — `.nav-badge`, which consumes the *declared* `--signal-amber-glow`, holds `rgba(240,168,48,0.25) 0 0 6px` throughout, proving a `box-shadow` from this file does reach computed style; and the backgrounds resolve to `rgb(74,222,128)`/`rgb(248,113,113)`, proving the rules **match** — without which `none` would have been vacuous. On `main` the CSSOM shows the declarations **present and parsed** while computed style is `none`, which is the mechanism stated directly.

⚠ **Two instrument bugs were caught before they became findings** — a CSSOM walker that treated every `CSSStyleRule` as a nesting container (modern Chrome gives style rules a `cssRules` property), and a first reading taken **mid-`transition`** that reported a washed-out background as if it were real. ⭐ *A measurement that disagrees with a known-good control is the instrument, not the result.*

⛔ **PRE-MERGE REVIEW CAUGHT AN OVERCLAIM INSIDE THE BUILDER'S OWN CORRECTION — the fourth time this repo has paid for that exact shape.** The Builder rewrote the `ENC-12` comment at `:5378` (correctly left in place — it is a **comment, not a consumer**, and the naive lint flags it as a phantom) because this diff falsified two of its three clauses. The rewrite then asserted that resurrecting the tokens would *"re-import a dual-source bug"* on the hero source-tag dot. **False on either reading:** the dot rule no longer references either token, and even with the reference restored `PhoneStatusHero.razor:15-16` sets `box-shadow` inline every render, which outranks any normal author declaration. **`StateColors` returns hard-coded `rgba()` literals, so the tokens have no bearing on that dot even in principle.** ⛔ **The dossier's own correction #1 carries the same defect** — it asserts both *"inline overrides unconditionally"* **and** *"making it reachable would paint the dot green during an amber `Ringing` state"*, which cannot both be true. **The Builder inherited the weaker half.** ⭐ *A correction is not exempt from the standard it is enforcing.*

⭐ **The prohibition was moved to where it can actually be disobeyed.** The `⛔ do not declare` note sat **5,300 lines** from the Signal Colors block, which is where anyone adding the tokens would go; a note now sits beside `--signal-amber-glow`. **This is the change most likely to make the decision survive contact with the next engineer.**

⚠ **The token-declaration lint was RUN, not committed, and it corrects the dossier.** With the two documented fixes — strip comments, allowlist runtime-set properties — it returns **exactly 2 violations against `main`** at the three cited lines and **0 against the branch**, so it was exercised in **both** directions rather than trusted on a green. ⛔ **But the dossier's allowlist of six is incomplete: it misses `--bubble-accent`** (9 consumer sites, injected inline by `SourceBubble.razor:15` and `MainLayout.razor:57,71`, with `design-system.css:2021-2022` documenting the injection). *"The scan returns exactly the two tokens"* holds only with a **seventh** entry. Committing the lint was left to Planner as new scope.

⚠ **This commit falsified text destined for another row's source file, and it was repaired here rather than left.** `design/plans/UX-1-the-shimmer-nobody-can-see.md` is still `📋` and held a verbatim XML `<remarks>` block citing `--signal-red-glow` as a **live** dangling consumer at `:5432` — a `UX-1` Builder pasting it would have shipped a false comment. Amended there and at §5.3; **no `UX-1` decision, task or scope was touched**, only citations this diff invalidated. Two further documents were **deliberately left as historical record** (`HANDOFF-phone-console-audio-and-canned-replies.md:756`, `PHN-2-retire-the-audio-element.md:965-966`) — their line sets were already stale and **their conclusions are still right and now stronger.**

⚠ **The reference search was run WITHOUT gitignore filtering**, which is the specific scoping that cost `KIOSK-3`. Survivors: this file's own comment, a **gitignored** `publish/` build artifact, and the non-shipped mockup under `docs/design-handoffs/design_handoff_phone_page/` — which is the *source the port came from* and the evidence for the transcription-residue finding, so it stays. **Zero references in any `.razor` or `.cs`**, and no dynamic construction (`setProperty`/`getPropertyValue` appear nowhere in `Radio.Web`'s JS or components).

⚠ **An incremental Release build reported `0 Warning(s)` and that is NOT the gate passing.** No C# project recompiled, because only CSS and markdown changed — the figure is *unmeasured*, not *better*. `--no-incremental` restored the real **47 / 0** equality. ⭐ *A gate that reads better than baseline for free is measuring nothing.* Suite: **3,863 passed / 5 failed**, all documented Windows-known-failing — the four `SrcVariableResamplerTests` plus `CoverArtArchive_ReturnsValidUrl_ForKnownRecording` at 18 s against its documented 15 s live-network timeout, which **passed** in an earlier run the same cycle.

⚠ **Merged, not deployed** — explicitly out of scope. Nothing reaches the appliance until someone deploys, and the stale `publish/` copy still holds the old references.

---

### UX-1 — Skeleton shimmer amplitude: a 6/255 gradient delta nobody could see, and the owner picked 56.

| Field | Value |
|---|---|
| Status | ✅ [#641](https://github.com/mmackelprang/RTest/pull/641) |
| Plan | [`UX-1-the-shimmer-nobody-can-see.md`](../design/plans/UX-1-the-shimmer-nobody-can-see.md) — ⚠ **its geometry half is SUPERSEDED and now carries banners saying so** |
| Spec / handoff | [GV-8 UAT `L-1`](../uat/2026-07-31-gv8-error-state/REPORT.md) · Designer answer 2026-09-07 · [night sitting](../uat/2026-09-08-ux1-shimmer-variants/NIGHT-SITTING.md) · [daylight sitting](../uat/2026-09-08-ux1-shimmer-variants/DAYLIGHT-SITTING.md) |
| Depends on | — _(no code dependency; it was gated on a design answer, then on two owner sittings)_ |
| Branch | `fix/ux-1-shimmer-amplitude` _(the row named `feat/ux-skeleton-shimmer-amplitude`)_ |

**Detail: [`queue/UX-1.md`](UX-1.md)** — the Designer answer, the aborted morning sitting, both owner sittings, and the shipped note.

⭐ **THE OWNER'S EYE OVERTURNED THE DESIGNER'S CENTRAL CLAIM, AND THE ROW GOT CHEAPER FOR IT.** The design answer that discharged the gate said **amplitude is the smaller half and geometry is the key lever**; the owner could see only the full-width shipping ramp and found even that *"very dim and not easy to see in a dark room."* **Geometry did not help; amplitude was the whole problem**, and the Designer's seed of 36 sat **below** the dark-room visibility threshold. ⭐ To its credit the Designer explicitly refused to endorse a landing value — *"a seed for the A/B, not an answer"* — which is exactly why this was A/B'd rather than built. **`56` (`#38383F`, delta 36, 6× the shipping delta) is the dimmest value clearly visible in a dark room AND in daylight**, so the expensive branch — *"the shimmer must adapt to ambient light"* — **did not fire**, and `66` never needs a night evaluation.

⛔ **THE ROW'S WHOLE RISK WAS ONE SHARED TOKEN, AND THE CENSUS EVERYONE QUOTED WAS SCOPED TOO NARROWLY.** `.skeleton-loading` took its middle stop from `var(--surface-overlay)`, a **surface** token. The row, the plan, the Designer and the daylight record all say *"20 consumers in `design-system.css`"* — **true, and three short of the app.** Re-derived on `main` @ `143d678e`: 22 textual occurrences in that file = 1 declaration + 1 prose mention in a comment + **20 consumers**, one of them the shimmer → 19 others; **plus three inline `style=` consumers at `PlayHistoryPage.razor:207,272,296`.** **Real blast radius: 22 other consumers.** ⭐ *A count is only as good as the tree it was taken over* — the same shape as `KIOSK-3`, whose *"zero consumers"* grep was scoped to `src/` while the consumer was a shell script, and `UI-11`, whose mutation ran under a `--filter` and was reported as *"the entire suite"*.

⭐ **THE GATE WAS A DEMONSTRATED DIFFERENCE PAIRED WITH A CONTROL, AND THE CONTROL IS THE HALF THAT MATTERS.** Computed middle stop `rgb(26,26,29)` → **`rgb(56,56,63)`**; **`.surface-overlay` and `.rz-dialog`, two *direct* consumers of the shared token, both held `rgb(26,26,29)` across the change.** A gate checking only the subject would pass just as happily on the re-theme this row exists to avoid. ⭐ **The instrument was validated before the result was believed** — 859 rules actually loaded (not UA defaults), `prefers-reduced-motion` **false** (so the flat-fill override was not silently answering instead), and ⭐ **the reading was proven animation-invariant rather than assumed**: sampled 420 ms apart while running, `background-position` moved `-136.261%` → `84.8031%` while `background-image` was byte-identical. **The animated property and the measured property are different properties**, which is what makes `UI-8`'s mid-`transition` trap inapplicable here — established, not hoped.

⭐ **Measured in the framebuffer too, and it calibrates on the published baseline exactly:** amplitude **6.0 → 35.83 levels**, min 20.0 both sides, max 26.0 → 55.83. ⭐ **`C-221`'s trap was DEMONSTRATED rather than cited** — naive adjacent-pixel differencing moves only **0.5 → 0.667** where the real change is 6×, i.e. nearly blind. ⚠ **And the plan's own §4.2 gate is internally inconsistent**: it defines `S` as a *peak* windowed slope but calibrates V0 against **0.034**, which is the *average* slope (`6/178`); the measured peak on the unfixed sheet is **0.052**, so Task 3's *"do not proceed past a V0 that disagrees"* **would have halted a correct instrument.**

⛔ **THE GEOMETRY HALF OF THE PLAN WAS NOT SHIPPED, AND THAT IS A DECISION.** Task 5b's narrowed `35%/65%` ramp was rated the larger half of the fix, but **the only experiment ever run on it was the `v1` harness, later found unable to measure what it claimed.** `56` was chosen on the `v2` ladder at the **shipping** geometry. Shipping the narrowed ramp would have put an unvalidated change underneath a validated one. The plan now carries banners at the top and at both tasks.

⛔⛔ **PRE-MERGE REVIEW CAUGHT THE BUILDER PROPAGATING A WRONG NUMBER INTO A PERMANENT ON-PAGE BANNER, and the shape is the row's own defect one level up: the instrument built to condemn an instrument had the same defect it was condemning.** `NIGHT-SITTING.md` § 2 explains the v1 failure as *"the band is on the element only ~0.49 s per 1.5 s cycle"*, *"two-thirds of every cycle static"*. **Both figures are swapped, because the arithmetic counts a single tile** — each `.vN .sk` sets `background` as a **shorthand**, which resets `background-repeat` to its initial `repeat`, so the 2W tile recurs and the band crosses the element **twice** per cycle. ⭐ **The Builder's own comment contradicted itself eight lines later**, correctly deriving *"4W of travel per 1.5 s yields one pass per 750 ms"* — a figure that is right **only** because of the tiling the duty-cycle claim ignored. **Sampled in Chromium at wall-clock intervals over two cycles: ON ~1.01 s, OFF ~0.49 s** (duty 0.63–0.67). ⭐ **The real mechanism is the TIMING FUNCTION, and it is a better explanation than a duty cycle:** `animation: shimmer 1.5s infinite` declares none, so `ease` applies and the sweep decelerates to **2.1 %/s against a median of 221.7 %/s** — a ~100× stall — producing a **~390 ms dead pause at every cycle boundary** and **~110 ms** mid-cycle. **A narrow band sits those pauses out; the shipping full-width ramp never leaves the element, so it cannot.** ⭐ *Right conclusion, wrong reason* — the deviation was always correct, only its justification was false. **Corrected in nine artifacts including the source record**, and the wrong figure was caught **before** it was committed to the banner a human opens in a browser.

⛔ **A LIVE FALSE CLAIM WAS FOUND IN THE ROW'S OWN EVIDENCE DIRECTORY.** `uat/2026-09-08-ux1-shimmer-variants/REPORT.md` still read *"The harness works and is reusable; the conditions were wrong"* — **the night sitting falsified the first half the next day.** `NIGHT-SITTING.md` recorded the flaw; `REPORT.md` was never corrected and `index.html` carried **no warning at all**, so **the one file someone would open in a browser was the one with nothing on it.** Struck, and `index.html` now opens with a banner kept deliberately **dim** — that page is judged in a dark room and a bright warning would wreck dark adaptation.

⚠ **THREE DEFECTS IN THE BUILDER'S OWN COMMENT, FOUND BY RE-DERIVING IT RATHER THAN RE-READING IT.** *"two `color-mix` recipes"* is **three** (the Designer said two, the plan said three, the Builder inherited the wrong one); *"56 answers yes and yes in both conditions"* **overclaimed** — visibility was asked in both, **calmness only at night**, and the daylight record *argues* rather than establishes that it does not bind; and *"was measured below the threshold"* became *"was judged below"*, because nothing was measured — an owner looked at a ladder. ⚠ **A commit message was wrong too**: `62549d87` said all four new tests fail on the pre-UX-1 stylesheet; **three do**, and the fourth correctly passes on both sides, being a guard against a future edit rather than a regression gate for this one. Corrected in the test's own remarks.

⚠ **TWO THINGS ARE OPEN AND THE PR SAYS SO.** Whether a steeper ramp would allow a *lower* amplitude is unknown; and **the plan's Task 0 dwell-time pre-check was never run** — one pass is 750 ms, so if production skeletons dwell for less, no shape completes a pass **at any amplitude**, and the owner judged a harness that animates continuously and cannot answer it. **The amplitude is now right; whether skeletons are on screen long enough to show it is not established.** Both filed in `design/FUTURE-WORK.md`, where the remedies are cadence or removal, not more amplitude.

⚠ **No test in this repository can see this change** — the four new tests assert CSS **source text**; neither the factory nor bUnit rasterises anything. **A green suite is not UAT for this row.** Measured in both directions: reverting the stylesheet to `main` gives **3 failed / 5 passed**. Gates: **47 warnings / 0 errors** (`--no-incremental`; an incremental Release build reports `0 Warning(s)`, which is *unmeasured*, not better) and **3,868 passed / 4 failed**, the four being the documented Windows-known-failing `SrcVariableResamplerTests`. ⚠ **Merged, NOT deployed** — explicitly out of scope; the coordinator deploys so the owner can see it.

---

---

## Historical narrative

> Moved verbatim from `BUILDER_QUEUE.md`. These sections documented a resolved blocker and the
> reasoning around it; they are kept for the record.

## ✅ Resolved — `PHN-1e`'s blocker, and what each half cost

**Filed 🚫 2026-09-04 (Builder). Cleared 2026-09-04 (Builder) — the row shipped as
[#561](https://github.com/mmackelprang/RTest/pull/561).** ⭐ **Kept in full rather than deleted, and
kept because the two halves resolved in OPPOSITE directions — one against the design, one against the
code — and a reader who sees only "resolved" would learn nothing from either.**

| | What was blocked | How it resolved | Cost |
|---|---|---|---|
| **B1** | A browser refresh stops attended playback (ADR-029 §7.3) | ⭐ **Owner decision `D30`: that is the WANTED behaviour.** The code was right; §7.3's *reasoning* was wrong | **Zero code.** The `CircuitHandler` shipped byte-for-byte as built |
| **B2** | §7.5's `/sleep` rule never fires on the idle timer, the case it was written for | **A second edge**, on the `ENC-6` seam `SetSleepScreenVisibleAsync(true)` | One method, one interface signature, 11 tests |

**The instrument that found both is the same one, and it is worth naming.** B1 came from an on-box
check the plan declared *unverifiable in a test host* and attached *"stop and re-plan"* to. B2 came
from the **comment-accuracy reviewer**, which is the second brief this cycle runs because Copilot is
out of quota. Neither is a thing a green test suite can produce.

### B1 — a browser refresh stops attended playback. ⭐ Resolved by owner decision `D30`: it is supposed to.

**What was measured, on the box, twice, at `dd8e85ec`:**

```
18:21:54.342 [INF] Last circuit closed with attended playback evp-23da… still live; stopping it (ADR-029 §7.3)
18:21:54.701 [DBG] Circuit opened; 1 live
```

`GET /api/audio/events/current` went `Playing` → `Stopped` **seven seconds into a forty-nine second
recording**, because the kiosk was reloaded. Deterministic, not a race: with two tabs the sequence is
**`2 → 1 → 2`** — the close arrives *first* — so with a single browser it is **`1 → 0 → 1`**.

**Why the plan's U3 was wrong.** It predicted `1 → 2 → 1`, the replacement circuit opening before the
old one closed. Inverted. ⚠ **And note that U3's *prediction* being wrong is not the point** — the
value was in declaring the ordering unverifiable and naming the observation that would settle it. A
plan that had asserted the same ordering with more confidence would have produced identical code and
no discovery.

**Why it is immediate rather than late.** `DisconnectedCircuitRetentionPeriod` (10 minutes here)
governs **unexpected** disconnects. A reload, a navigation or a tab close is a **graceful**
termination and Blazor disposes the circuit at once. The retention window never enters the refresh
path — so `OnCircuitClosedAsync` is **bimodal, immediate or ten minutes, with no indication of which**.

**⭐ THE RESOLUTION, AND IT WENT THE OTHER WAY FROM EVERY OPTION THIS SECTION ORIGINALLY LISTED.**
Owner decision **`D30`**, 2026-09-04: *"If the page reloads mid-voicemail, the audio should fail. If
the user wants to hear it they can replay."* So:

- **`AttendedPlaybackCircuitHandler` ships EXACTLY as built.** No grace period, no circuit-identity
  matching, no survival mechanism — ⛔ **and none to be proposed as a future row.** All three options
  this section originally offered the Planner (drop §7.3; a grace period; distinguish graceful from
  dropped) are **withdrawn**, refused on the decision rather than on their merits.
- **What fell was the ADR's prose, not the branch's behaviour.** §7.3's worked example, its
  retention-window claim, and its self-description as *"the weakest of the three defences"* are all
  struck — under `D30` the rule is **promoted** to the mechanism that implements the decision in this
  box's resting configuration, with the 300 s cap as the backstop behind **it**.
- ⚠ **One divergence recorded rather than decided:** with a second browser open a reload is
  `2 → 1 → 2` and stops nothing, so the rule implements `D30` literally only in the single-browser
  case. The only mechanism that would close it is the ownership model ⟨A1·4⟩ deleted; the divergence
  is benign, because a client still holds the transport.

**⚠ The claim this section made that did NOT survive.** It said *"as built, every reachable firing of
this backstop is a false positive."* That was correct **against §7.3's stated goal** and is **false
against `D30`'s** — the identical firing is now a true positive. It is preserved because the way it
stopped being true is the whole content of the amendment: nothing measured changed, only the
objective.

**Record:** ADR-029 §16 (Amendment 2), `design/DECISION-LOG.md`, and the `D30` register entry in
[`docs/HANDOFF-GA-PUNCH-LIST.md`](../handoffs/HANDOFF-GA-PUNCH-LIST.md) §7 — which the ADR deliberately left for
this cycle to file, and which this cycle filed.

### B2 — ADR §7.5's `/sleep` rule did not cover the idle timer, which is the case it was written for. ✅ Fixed in this row.

Found by the comment-accuracy reviewer and confirmed. §7.5's premise is *"the console can put itself
into a layout with no stop control, **on an idle timer**, while a voicemail is playing."* The rule
shipped in `SleepService.EnterSleepAsync`, and **the idle path never reaches it**: `idle-dimmer.js`'s
`navigateToSleep('idle')` only sets `window.location.href = '/sleep'`, carrying its own comment that it
deliberately does not call `SetSleepAsync` because idle navigation must not pause playback. So
`IsSleeping` is **false** on that path and the obvious predicate is the wrong one.

**Fixed with a second edge, per ADR-029 §16.5 — and the two are not redundant:**

| Edge | Expresses | Is the ONLY stopper for |
|---|---|---|
| `SleepService.SetSleepScreenVisibleAsync(true)` | the **no-transport surface** went up | the **30-minute idle timer** and a **direct navigation** — the routes that reach `/sleep` without parking audio |
| `SleepService.EnterSleepAsync` | the **room is being parked** | the Sleep pill, the server push, and the entries with **no browser at all** — `POST /api/system/sleep`, the encoder long-press |

⚠ **Read the second column carefully, because a first draft of this row got it wrong** and the
adversarial review caught it. The screen edge does not *stop anything* on the pill or the server
push: both park audio first, so by the time `Sleep.razor` reports itself there is nothing left to
stop. Every route is covered; which edge covers it is what matters when one of them changes.
⚠ **ADR-029 §16.5's own table says this edge "covers rows 1, 2, 3, 5"**, which is true of *producing
the fact* and false of *stopping the playback*. Worth an Architect's eye on the next pass — this row
did not amend the merged ADR.

⭐ **AND THE PREDICATE IS THE REPORT, NOT A TRANSITION OF `ConsoleWakeState` — a pre-merge
correction, and the sharpest finding of the cycle.** The rule was first written as *"stop when
`WakeState` leaves `Awake`"*, with a comment arguing it *"cannot suppress a stop"*. It can:
`Sleep.razor`'s dispose report is best-effort behind a 2 s timeout and `MainLayout`'s corrective
`false` is fire-and-forget with the failure swallowed, so **losing both leaves the flag reading
`true` while the console is genuinely awake on Home** — the tree documents both halves in comments.
A voicemail then starts, the idle timer lands on `/sleep` thirty minutes later, the page reports
`true`, nothing *changed*, and a transition rule **does not fire**. That is §7.5's own failure,
produced by the rule written to prevent it. A second, independent loss: with no lock, the "after"
re-read could observe a *concurrent* report's write, which a kiosk reload while on `/sleep` produces
naturally. Deciding from the report's own argument closes both by construction.
⚠ **"Never polled" is untouched** — still driven by a client's report, no loop, no timer, and
`WakeState` is now not consulted at all, which §16.5 also asks for. Idempotence moved somewhere
stronger: the stop decides on the playback's **state**, so a repeat report finds a terminal snapshot
and does nothing — and that holds across *different* clients, which an edge on one global flag
cannot see.

⚠ **`ISleepService.SetSleepScreenVisible` became `SetSleepScreenVisibleAsync` and the stop is
AWAITED.** §16.5 left that choice open and argued for awaiting on **C-49**'s own lesson — this arc has
already paid once for a stop that nothing observed. `TheReportDoesNotAnswerUntilTheStopHasCompleted`
reds under `_ = StopAttendedPlaybackAsync()`.

⚠ **How B2 survived design review, which is the transferable half.** The false claim propagated
through **four** documents — ADR §7.5 → plan constraint **C-51** → the branch's comment in
`EnterSleepAsync` → the PR body — each restating the one before it. **Not one of them checked
`idle-dimmer.js` against the claim**, and that file contradicts it in a comment written for exactly
this reason.

### What the two reviewers found, and the one thing deliberately NOT fixed

Copilot is out of quota, so two adversarial reviewers ran with different briefs — **lifecycle,
concurrency and the wire contract**, and **comment-and-test accuracy**. Third cycle running that this
pairing has earned its cost.

**Fixed in this row** — one behavioural defect in the day's own change, three latent hazards, four
tests that could not fail, and seven comments that asserted more than the code did. The defect and the
hang are the two worth remembering:

- ⭐ **The sleep edge could be SUPPRESSED by a stale flag** — see the predicate note above. Found by
  the comment reviewer, attacking the sentence *"it cannot suppress a stop"* rather than the code.
  ⚠ **The comment was written the same day, by the Builder, in the fix for the previous cycle's
  finding.** That is the shape `CLAUDE.md` § *Pre-Merge Review* names: a comment offering a reason a
  thing is safe, where the reason is the claim to check.
- ⚠ **A wedged stop made the console UNWAKEABLE.** `EnterSleepAsync` calls the attended-playback stop
  while holding `_lock`, and `WakeAsync` takes the same `_lock` — so an unbounded
  `IEventPlaybackService.StopAsync` parks the encoder, the screen tap and the REST wake behind it at
  once, and this repo has a documented class of hang in exactly that layer. Time-boxed at 3 s.
  Falsified by removing the bound: **the test hangs rather than failing.**
- The cap's timer callback was a **process kill** (unguarded `TimerCallback`; `ILogger` rethrows
  provider exceptions), `OnCircuitOpenedAsync` could **strand the circuit count** so `D30`'s rule
  silently never fires again, and `MaxPlaybackSeconds` had **no upper clamp** — over ~49.7 days
  `CreateTimer` throws *after* `PlayAsync`, failing every attended playback under a generic reason.

⛔ **DEFERRED, deliberately, and it is a real defect: `AudioStateStore.NotifyAsync` awaits only the
LAST subscriber of a multicast `Func<Task>`.** `await handler.Invoke()` on a multicast delegate returns
one task, so earlier subscribers run to their first `await` and their continuations are never observed
— the `try`/`catch` around it protects exactly one of N. The store is a **singleton** and every
circuit's components subscribe, so N > 1 is the normal multi-client state.
**Why deferred rather than fixed here:** it is **pre-existing and shared by all eleven events on that
store**; `EventPlaybackChanged` merely inherits it. Fixing it correctly means iterating
`GetInvocationList()` and awaiting each, which changes the failure semantics of ten events this row
does not own — the kind of unrelated blast radius the `PHN-1e`/`PHN-1f` split exists to refuse.
⚠ **It is worth a Planner row, and PR 6 is the deadline that matters**, because PR 6's stop chip is the
first consumer that will hang off `EventPlaybackChanged` on every circuit at once.

### `UI-6` — the tiering argument, and the two counts the deferral note got wrong

✅ **FILED 2026-09-04 (Builder, `PHN-1f` cycle) as queue row `UI-6` and punch-list §5 `UI-6`.** The deferral note
immediately above is what proposed it. Its *defect* description is right and is carried forward unchanged; its
**tiering and its deadline are not**, and `PHN-1f`'s planning pass corrected both against merged code at `4ec0fb85`.
Recorded here rather than by editing the note, because the note is the record of what the `PHN-1e` cycle believed.

**1. "Shared by all eleven events" overstates the reach: nine of the eleven have ZERO production subscribers.**
`AudioStateStore` is injected in exactly **one** place in the whole tree — `MainLayout.razor:20` — and subscribes
exactly **two** of its events: `EncoderConfigStatusChanged` (`:402`) and `EncoderConnectionChanged` (`:403`). Its only
other consumer, `AttendedPlaybackCircuitHandler`, subscribes to nothing; it reads `EventPlayback` directly.
⚠ **The count that looks alarming comes from `AudioStateHubService`, a different type** — most `@inject`ed fields
named `AudioState` in this repo (e.g. `Sleep.razor:13`) are the **hub service**, not the store. That naming collision is
almost certainly what produced the "all eleven" reading.

**2. PR 6 is NOT the deadline.** `EventPlaybackChanged` has **zero** subscribers today, and PR 6 takes it to **one**.
A multicast defect needs **N ≥ 2** to bite: with one subscriber, `Invoke` returns that subscriber's own Task, it is
awaited, and its exceptions are caught — **no defect at all.** What crosses the threshold is a **second circuit**: the
store is a singleton and `MainLayout` is per-circuit, so two open browsers already give `EncoderConnectionChanged` two
subscribers **today** — the box's documented second-browser case (ADR-029 §16.3 P4), not a hypothetical.

**3. P2 on punch list §1's own criteria**, which tier by consequence in the cabinet:

- **(a)** wrong or dangerous on day one — no. **(d)** substrate for verification — no. **(e)** permanent at install — no.
- **(c)** unrecoverable without a laptop — **no.** `ThrowUnobservedTaskExceptions` is **not set anywhere in the tree**, so
  on .NET 10 an unobserved task exception is swallowed at finalization. There is no process-crash path and nothing wedges.
- **(b)** *"the machine reports success and does nothing; a control does nothing"* — **not met by the async half.** Every
  subscriber still runs synchronously up to its first `await`, and both live handlers reach `await InvokeAsync(…)` there,
  so the re-render **is** dispatched on every circuit regardless. What is lost is a log line on a failure, plus the fact
  that `NotifyAsync` returns early. **The synchronous-throw half COULD meet (b)** — one bad subscriber starves the rest —
  but neither shipped handler can throw synchronously: both open with a null-guarded property read
  (`MainLayout.razor:1329`, `:1345`) before their first await.

⚠ **What would move it to P1, stated so the tier can be re-argued rather than re-guessed:** a store subscriber whose
handler either (i) can throw **before** its first `await`, or (ii) does work after an await that the *caller* of
`UpdateX`/`NotifyAsync` depends on having finished. Neither exists today, and **PR 6's chip is very unlikely to be
either** — a chip handler is `await InvokeAsync(StateHasChanged)`, the same shape as the two that already exist.

**Ordering call: it can land AFTER PR 6, and it should not block it.** PR 6 does not change the reachability threshold,
and the fix touches the failure semantics of ten events PR 6 does not own — exactly the unrelated blast radius the
`PHN-1e`/`PHN-1f` split exists to refuse. ⚠ **But it should land before whatever adds a SECOND subscriber to any one
store event**, and PR 6 is the row most likely to be followed by one. **Queued now at P2, unblocked; clear it in any
cycle with slack** — including before PR 6 if one appears, since it is half a day and touches no file this arc needs.

### What was never blocked, and is verified on the box

All at `dd8e85ec`, on the appliance. Recorded so nobody re-runs them:

- **U1 SETTLED — the payload survives the real `JsonHubProtocol`.** Two `Received EventPlaybackChanged event` lines in the Web log, emitted *inside* the typed `On<EventPlaybackSnapshotDto?>` handler, so deserialization succeeded; zero errors. `GET /current` returned `"state":"Playing"` as a string on the same playback. **C-47 is correct and this is the half that makes `PHN-1f`'s new state deployable without a lockstep Web build.**
- **U2 SETTLED — a singleton `CircuitHandler` receives every circuit's callbacks.** Count went `1 → 2` across two independent circuits. No fallback to a scoped registration is needed; the plan's Task 7 shape is right.
- **The max-duration cap works on real hardware.** Cap temporarily set to 20 s against a 42 s recording: `Playing` at t+17 s, `Stopped` by t+27 s, with `[WRN] … reached GvMedia:MaxPlaybackSeconds (20s)` in journald. Config restored afterwards. ⭐ **And it is now provably load-bearing in a test host too**, which matters because Amendment 2's P6 reasoning depends on the cap firing: removing `ArmDurationCap` reds 2 tests, and keeping the timer while dropping its dispatched `StopAsync` reds the same 2 — so the tests pin the **stop**, not merely the timer.
- **The `/sleep` rule works for the path that reaches it.** `Playing` → `POST /api/system/sleep` → `Stopped`, and waking does **not** resume — C-51's surviving half.
- **U3 is not on this list, and that is the point of the list.** It is the one that resolved against the design; see B1.

### On-box UAT of the new edge, 2026-09-04 — including the latency ADR §16.5 asked for

Deployed to `radio` and driven through the real controller, real DI and real JSON; both services
SHA-verified, kiosk relaunched and live each time.

⚠ **RUN TWICE, AND THE SECOND RUN IS THE ONE THAT COUNTS.** T1–T4 were first measured at `947fb2e`,
**which carried the transition predicate the pre-merge review then replaced.** Publishing those
numbers for the shipped build would have been the "measured several commits back" mistake this queue
has had to retract before — so T1 and T3 were re-run at `01dec7f`, and **T5 exists only at `01dec7f`,
because it is the case the change was for.**

| # | What was driven | Result |
|---|---|---|
| **T1** | `POST /api/system/sleep-screen {visible:true}` with a live playback, **no browser and no `EnterSleepAsync`** — re-run at `01dec7f` | `Playing` → `Stopped`. `isSleeping` stayed **false** throughout — the idle-path state, where the old rule did nothing. The API log carries `Sleep stopped attended playback evp-52d6…` with **no preceding `Entering sleep mode`**, which is what isolates the new edge from the old one |
| **T2** | The idle timer's own mechanism — `window.location.href = '/sleep'` driven over kiosk CDP — with a live playback | Stopped **592 ms** after the navigation. ⚠ **The CIRCUIT rule won on this path**, logging `Last circuit closed with attended playback … still live`. That is ADR §16.1's predicted overlap, which it marked *"derived from the mechanism, not measured"* — **now measured.** The two rules are not redundant; they overlap on exactly this path |
| **T3** | `{visible:false}` (what `MainLayout` reports on every navigation home) with a live playback — re-run at `01dec7f` | Still `Playing`. The inverse holds |
| **T4** | ⭐ **The latency §16.5 item 2 called "plausibly seconds" and left UNMEASURED** — hard navigation → the sleep screen reporting itself | **112 ms / 113 ms / 140 ms** over three runs, verified with the page really at `/sleep` and Blazor connected. It is milliseconds, not seconds |
| **T5** | ⭐ **THE STALE-FLAG CASE, at `01dec7f`** — flag already `true`, a **new** playback starts, then a report that is **not a change** (what the idle timer sends when the flag was never cleared) | `Playing` → **`Stopped`**. ⛔ **Under the transition predicate this stops NOTHING** — it is the defect the comment reviewer found, and this is it reproduced and closed on real hardware rather than only in a unit test |

⭐ **T2 also settles a MEDIUM the lifecycle reviewer could not settle from the tree.** This row moves
`IEventPlaybackService` (and `GvMediaClient`, `AudioFileEventSourceFactory`, `ITTSFactory`,
`IDuckingService` with it) from lazy construction to **eager, at host start**, because
`AudioStateUpdateService` is a hosted service that now resolves it in its constructor — so a
construction failure changes from *"a 500 on the first voicemail"* to *"`radio-api` fails to start"*,
i.e. a restart loop on a headless appliance. `CustomWebApplicationFactory` strips every
`IHostedService`, so **no test in the suite covers it**. The deploy did: `radio-api` came up, answered
`/api/health/version` at the right SHA, and served every check above.

⚠ **T2 and T4 were not re-run at `01dec7f`, and that is defensible rather than an oversight:** T2's
result is that the **circuit** rule wins the hard-navigation path, and the circuit rule is byte-for-byte
unchanged by the review; T4 measures how fast `Sleep.razor` reports itself, which is a Blazor render
latency the predicate does not touch. Said here rather than left for a reader to assume.

⚠ **What was NOT re-run at all, and why:** `U1` (the payload survives the real `JsonHubProtocol`) and `U2`
(a singleton `CircuitHandler` sees every circuit) were settled on the box by the previous cycle and
are unchanged by this one. `U3` needed no re-run because `D30` settled it as a decision rather than a
measurement.

### Two plan defects found by the same cycle, both fixed here

- **Task 12's scope gate contradicted Task 10c.** Gate 2 grepped the diff for the queued-state literal and expected nothing; Task 10c ⭐ *required* that literal in `AttendedPlaybackCircuitHandlerTests`. Scoped.
- **Task 8's `ANaturalEndDisarmsTheDurationCap` could not fail as specified.** Its `StopCalls` assertion held whether or not the disarm existed, because `ClaimTerminal` absorbs the late stop before it reaches the source — measured, **62/62 green with the disarm deleted**. Rewritten to assert on the cap's own log line, which goes red under that mutation. The plan's stated reason (*"it would only touch the source a second time"*) was wrong.

---

---

## Session log

> The `Last updated` / `Prior entry` blockquote stack that used to sit in the index header.
> 44 entries, ~157 KB — it was the single largest block in the file and none of it was queue state.

> **Last updated:** 2026-09-05 (Builder) — ✅ **`PHN-5` MERGED as [#580](https://github.com/mmackelprang/RTest/pull/580). Eleven log sites across SEVEN files and three assemblies stop writing phone numbers and contact names to disk.** ⭐ **THE FIND OF THE CYCLE IS THAT THE LEAK WAS ALREADY REALISED, AND NO AMOUNT OF READING THE REPO COULD HAVE ESTABLISHED IT.** The plan said *"No box was touched"* (§7.2) and `C-94` recorded that whether RotaryPhone actually pushes an `IncomingCall` was **"NOT VERIFIABLE FROM THIS REPO"**. Checked on `radio` during the cycle: `grep -c 'Incoming call from' /opt/radio-console/logs/web-*.txt` returns **3 in `web-20260901.txt`**, each carrying a full E.164 number (`[INF] … PhoneHubService: Incoming call from +###########`, digits masked here), and the API sink returns **0**. So `P8` fired three times and **three real subscriber numbers are at rest on the appliance today** — this was never latent. ⚠ **The recovery check `FUTURE-WORK.md` proposed could never have found them**: it named `radio-*.txt`, which is `Radio.API`'s sink, while `:82` is a `Radio.Web` line writing to `web-*.txt`. **The journald half is measured too** — `journalctl -u radio-web` carried **24 `[INF]` lines in 30 minutes**, and the 2026-09-01 calls are missing from it only because the journal's oldest `radio-web` entry is `2026-09-02T04:58`: rotation, not absence. That is `C-93` proven rather than inferred. ⭐ **The fix reuses `LogSafeText` rather than minting a second idiom** — `ForPhone` → `phn:{8 hex}` over the **normalised** number (hashing raw would give one caller three tokens), contact names **deleted** rather than tokenised, and the inline `***{last4}` idiom **removed**. ⚠ **This REVERSES `TTS-11` §6.1's recorded expectation** that these sites would keep `***{last4}`; the PR body argues it. ⚠ **PRE-MERGE REVIEW CAUGHT A REAL ONE, AND THE FIX FOR IT PRODUCED THE CYCLE'S BEST MEASUREMENT.** `P7` passes `e.PhoneNumber` — **capital P** — and every lint rule is `RegexOptions.Compiled` with never `IgnoreCase`, so the new `phoneNumber` rule covered **ten of eleven** sites while the file's own summary claimed eleven. Worse, the *original* `P7` leak travelled under the identifier `announcement`, which no rule can ever key on. Measured: with the original line restored, the new behavioural test goes **RED** and the lint stays **GREEN** — so a rule alone would have left the real regression shape unguarded. Both were added. ⚠ **A mutation that did NOT go red is a finding, and one didn't**: the first `P11` test passed a null `HttpClient` expecting an NRE to reach `ContactResolutionService`'s catch, but `PbapApiService` swallows everything into `Unavailable`, so it was green **and stayed green with the fix reverted**. Rewritten against a throwing `ILogger`. ⚠ **Two unrelated defects repaired in `LogSafetyLintTests`, named so the diff is not read as scope creep**: its `SafeCall` regex did not match `ForPhone` (so the new rule would have flagged every line the row FIXED), and **the lint failed in any checkout whose path contains a `worktrees` segment** — a live defect on `main`, whose own `<remarks>` asserted the case was handled and was wrong. ⭐ **The durable deliverable is the lint rule**, now global with **zero exemptions**, clean on its first run — Task 8 held to estimate. ⛔ **Filed, not fixed:** the `PhoneIntegration:Enabled` asymmetry (**exactly one reader in all of `src/`**; `Radio.Web` never binds the section) and `IntegrationsController.cs:215-223` reporting `Enabled = true` unconditionally. Both behavioural, both the owner's call. ⚠ **Two things for the owner:** the three numbers already on `web-20260901.txt` are **not** scrubbed by this PR (retention is 7 files, so they age out in days — scrubbing operator data is not a logging fix's business), and **`CLAUDE.md`'s `LOG-11` paragraph should follow** — it is true of `Radio.API` and misleading about `Radio.Web`, deliberately not edited inside a feature PR.
>
> **Prior entry — 2026-09-05 (Builder):** ✅ **`PHN-4` MERGED as [#578](https://github.com/mmackelprang/RTest/pull/578). The composer is gone and the console says why.** The conversation pane's compose slot now holds Designer's tier-3a pill — **`Replies are turned off.`** — unconditionally, closing UAT **F-3** and answering the handoff's open **Q3**. ⭐ **ALL THREE OF THE ROW'S TRAPS WERE REAL, AND THE ROW WAS RIGHT ABOUT TWO OF THEM AND WRONG ABOUT THE THIRD.** **(1) The CSS.** Confirmed by opening the file: `5842-5859` is **live** (`.skeleton-feed-chip`, `.msg-list`, `.msg-bubble`) with five consumers, one of which — `PhoneMessagesPanel.razor:580` — is **outside the texts surface entirely**, so deleting it would have broken the *calls* feed skeleton too, a consequence the row did not name. `5916-5934` is the dead block, and `.texts-compose` survives inside it. **(2) `GvBridgeSendService` is DELETED, not corrected** — the row removed its last consumer, and its three false statements (*"the endpoint … does not exist yet"*, *"SMS send is not built on RotaryPhone yet"*, and the shipped user-facing *"Texting send is coming soon."*) were the argument for deletion rather than for a comment fix: correcting comments on a class with zero callers preserves the thing that will rot. Its DI registration, its `SendSmsRequest`/`SendSmsResponse` DTOs and its dedicated test file went with it. ⚠ **(3) THE `data-keyboard` PREMISE IS FALSE AS STATED, AND `virtual-keyboard.js` WAS DELIBERATELY NOT TOUCHED.** The row says the numeric-layout **branch** loses its last caller. Measured against `detectInputMode` (`:326-347`), the numeric layout has **four** entry routes and `data-keyboard` is only the first; `type="number"`, `inputmode="numeric"`, `inputmode="decimal"` and the RadzenNumeric `.rz-spinner` wrapper all still reach it, with **~60 live call sites in `SystemConfigPage.razor` alone** plus `RadioPage` and `RadioControlPanel`. **What actually drops to zero is the two-line attribute opt-in, not the layout** — and that is a generic seam of a shared component, so removing it would have been a real regression dressed as a cleanup. The same overstatement is in [ADR-029 §11.5](../../docs/decisions/2026-08-03-gv-audio-through-engine.md) and in `FUTURE-WORK` §12; the `FUTURE-WORK` copy is corrected, the ADR is left as the historical record it is. ⭐ **The row's two "phantom" warnings were correct** — no segment counter and no `＋ New` exist, and neither was hunted for. **One thing the row did not list and §C6 did:** the empty-conversation copy becomes **`No messages in this conversation.`** — *"Start the conversation below."* pointed at a composer that no longer exists, which is UAT **F-2**. ⭐ **The judgement call worth recording: the pill does NOT fall back to tier 3c.** The old bar showed *"Texting unavailable"* when Google Voice was reconnecting; under `D31` that string promises replies resume on reconnect, which is false, so 3a wins even in the degraded state. A regression test pins it, and its comment says out loud that with nothing reading availability today the assertion **cannot fail for current code** — it is a guard against reintroduction, not evidence of a live gate. **UAT was driven in a real browser at 1920×720**, not deferred: a stub RotaryPhone served two GV threads, and both states were observed — a populated conversation with bubbles, day separators and the amber pill and **no composer**, and a genuinely-empty thread showing the new copy above the same pill. **0 console errors, 0 warnings.** ⛔ **Nothing was deployed to `radio`** — owner away from the cabinet. ⚠ **Pre-merge review caught one defect, and it was this repo's signature class:** `PhoneMessagesPanel.razor:182` still said *"Compose … handled by PhoneTextsPanel"* — a comment made false **by this PR's own deletions**, one line above the call site it describes. Fixed. 🔓 **`GV-9` is now safe to claim** — the `New message` button inside its empty-state block is gone, so the ordering note between them is discharged. 📝 **`RotaryPhone:Gv:SendEnabled` now has ZERO code readers** and survives only as two config declarations; left in place deliberately rather than removed in a PR that cannot deploy to verify the overlay-seeding path `OPS-7`/`OPS-8` just touched.
>
> **Prior entry — 2026-09-05 (Builder):** ✅ **`OPS-8` MERGED as [#576](https://github.com/mmackelprang/RTest/pull/576). `deploy-to-pi.sh` no longer destroys the operator's Production config on every run.** Both remote `sudo rsync --delete` invocations now carry `--exclude='appsettings.Production.json'`, paired with a per-destination seed block from `deploy/raspberry-pi/` — the exclude alone would have left a fresh Pi with no overlay at all, which is why the row said the two flags were not the fix. ⭐ **THE MOST REUSABLE FINDING IS THAT PRE-MERGE REVIEW CAUGHT A DATA-LOSS BUG THIS PR ITSELF INTRODUCED.** The first implementation signalled presence by *a line being printed* and absence by *that line's omission*, so contaminated stdout read as “absent” and seeded **over** a live overlay — measured, not theorised: harness case F took `api` from `3a49d9f5388e` to the seed `68ba7537fa82` with **exit 0 and no complaint**, and the CRLF case destroyed **both**. The probe now demands an explicit `PRESENT:<dest>` / `ABSENT:<dest>` verdict per destination and aborts on neither. ⭐ **TWO INSTRUMENT BUGS WERE FOUND IN THE HARNESS ITSELF, EITHER OF WHICH WOULD HAVE MADE THE EVIDENCE WORTHLESS** — the baseline followed `HEAD`, so once the fix committed the “unmodified” script reported a clean pass and the harness said there had never been a bug; and `run_one … || FAILED=1` suppressed `errexit` for the whole dynamic extent, hiding the one case whose only error handling *is* `errexit`. Validate the instrument, then re-validate it after the fix lands. ⚠ **THE `chown` IS UNVERIFIED** — `ssh`/`scp`/`sudo`/`chown` are shimmed and no host was contacted; only `rsync` (3.2.7) is real. `OPS-7`'s real-`ssh`-at-a-scratch-path route was **not** taken, so this is a weaker claim than the row asked for. ⚠ **FRESH-PI BEHAVIOUR CHANGE, DISCLOSED:** `api/` now gets an overlay where it previously had none, pinning `PreferredDeviceId` to `playback-12` and Cast to `DirectChannel`; convergent with what `Deploy-ToPi.ps1` already seeds, not novel. 🔓 **`FUTURE-WORK` §28 FILED, NOT QUEUED:** `Deploy-ToLinux.ps1` still has the omission-form probe — **the weaker script is the one that deploys the cabinet.** Planner's call.
>
> **Last updated:** 2026-09-05 (Planner) — ⭐ **TWO PLANS WRITTEN: `PHN-3` 🆕📋 (a brand-new row — it never had one) AND `PHN-5` 📋 (widened by owner decision from four sites to eleven).** Both are the phone arc's tail: `PHN-3` is **Feature B**, the eighth and last PR of ADR-029, and `PHN-5` is the PII-in-logs defect `PHN-1b` filed and `TTS-11` deliberately declined. ⭐ **`PHN-3` had no row in this file at all** — the token appeared four times in prose and never as a table row, while the punch list has listed it under §4.4 since it was written, with **`Queued? No`**. That cell is now corrected. ⚠ **The §9 tier counts do NOT move, and that is stated rather than left to inference:** P1 reads *“38 listed, 34 open”* and `PHN-3` was always in that list — queueing is not shipping, so `listed` and `open` are both unchanged; the count moves when the row merges, and it is Builder's to move then. `PHN-5` touches no count at all because it has no punch-list row (it *“was minted past”* the `PHN-1…PHN-4` mapping; punch list `:1441`). ⚠⚠ **ONE FINDING CHANGES HOW THIS WHOLE REPO READS ITS OWN LOGS, and it is not confined to either row.** `CLAUDE.md` records `LOG-11` as *“journalctl only carries WARNING and above”*. **That is true of `Radio.API` and false of `Radio.Web`.** The API adds its console sink in code with `restrictedToMinimumLevel: Warning` (`Radio.API/Program.cs:48-53`); `Radio.Web` declares its console sink in `appsettings.json` with **no restriction**, at `MinimumLevel.Default: Information` — so **every `Radio.Web` Information line is in `journalctl -u radio-web`**. Consequence for `PHN-5`: the row's *“latent until `PhoneIntegration:Enabled` flips”* is **false for five of its eleven sites**, because `Radio.Web` never binds that section and starts `PhoneHubService` unconditionally (`Program.cs:652-653`) — **a raw phone number is written to journald on every incoming call, on a stock box, today.** Consequence for everyone else: an `Information` line added to `Radio.Web` is a journald line, on a box where log volume correlates with audible audio distortion. **The `CLAUDE.md` correction is recommended to the owner and deliberately NOT made here** — that file is shared context and editing it inside a feature pass is how two sessions end up disagreeing about it; the plan puts the fact next to the sink it describes instead (`PHN-5` Task 7). ⚠ **A live test defect on `main`, MEASURED not reasoned:** `LogSafetyLintTests` **fails in any checkout whose path contains a `worktrees` segment** — `FindRepositoryRoot` filters out its own only candidate and asserts *“could not settle on a repository root”*. `D:/prj/RTest/worktrees/` is the convention this repo already uses, so **any Builder working in a worktree meets it on their first `dotnet test`**. The file's own comment claims this case is handled and is wrong. `PHN-5` Task 8c fixes it in one line and §6.5 offers it as a separate row if the owner would rather keep it out of a PII fix. 🔵 **TWO THINGS PUT TO THE OWNER, both recorded rather than assumed.** **(1)** `PHN-5` **reverses** `TTS-11` §6.1's stated expectation that the phone sites would keep the file's local `***{last4}` idiom: the plan deletes it and extends `LogSafeText` with `ForPhone` → `phn:{8 hex}`, on the argument that against the documented threat (*a person reading Settings → Logs*) a hash is strictly stronger than last-4, which identifies a known contact instantly. §7.3 names exactly what would falsify that. **(2)** `PHN-3` is the row where ADR-029 §9's accepted trade — *“private SMS bodies reach Google's TTS API on each play”* — **starts actually happening**, because the owner's own amendment replaced the local-`espeak-ng` pin with *“the currently selected engine”* and `TTS-9` then deleted eSpeak, so *“keep it local”* is no longer one config key. The decision looks settled and neither plan re-opens it; it is surfaced because a row that first realises a privacy trade should say so out loud. ⛔ **No source file was edited by this pass** — two plans, two queue rows, one punch-list cell.
>
> **Last updated:** 2026-09-05 (Builder) — ✅ **`OPS-9` MERGED as [#574](https://github.com/mmackelprang/RTest/pull/574). The sync gate now reads the transfer it names.** Both scp-fallback blocks capture each native call's exit code at its call site, reusing `OPS-7`'s `$moveExit` idiom rather than adding a second pattern to the same script. ⭐ **THE ROW SAID "LATENT ON A RARELY-TAKEN PATH". MEASURED, THE PATH IS THE ONLY ONE THIS DEV BOX USES.** `rsync` is not installed here at all — `Get-Command rsync` fails in PowerShell 7.6.5 with and without profile, `where.exe rsync` finds nothing, no binary in the Git-for-Windows tree — so `$useRsync` is `$false` and **every deploy launched from this machine takes the scp fallback**. Note the precise correction, because the row's other half survives: *"rarely taken"* was wrong; *"it has not bitten"* may still be right, since masking only costs something when a transfer actually fails. The accurate description is **live but unfired**, not latent. Measured on one machine; others not claimed. ⭐ **THE ROW DESCRIBED ONE MASKED FAILURE AND THERE WERE TWO — the second was found by the pre-merge review, by falsifying this Builder's own verification.** The first matrix failed every `ssh` at once, which made a prep-`ssh` failure look unchanged; failed independently, it went from **exit 0 with no message** to caught. `scp -r` creates its own `-tmp` destination, so a failed prep let the transfer proceed, the `mv` into a never-created staging dir failed into `/dev/null`, and the block reported success **with the staging directory absent**. ⚠ **That is a promotion of a previously-ignored exit code — a deploy that used to limp past a broken prep step now stops at it** — and it is exactly what `FUTURE-WORK` §26's own *"verify before tightening"* gotcha warns about while naming only the `scp`. **Verification was a harness, not a deploy:** the real region extracted from `main` and from the branch, run with `ssh`/`scp` shimmed, instrument validated first. **No deploy was run against `radio`** — owner absent, box on WiFi. So the PowerShell exit-code sequencing is proven and the remote `ssh`/`scp` semantics are not. **Three defects self-caught before review**, worth recording because two are this repo's signature failure: a comment that **invented a rationale and attributed it to `OPS-7`'s comment**, an over-quantified claim about `$PSNativeCommandUseErrorActionPreference`, and a **temp-dir leak this branch itself introduced** by making the tidy-up conditional (fixed in the prep step, which now self-heals). **`FUTURE-WORK` §27 filed, not fixed:** the staging `mv` still cannot report failure — stderr to `/dev/null`, `;` chaining, `rm -rf` last. Narrowing it needs the fallback driven against a real box, and the `rsync`-on-missing-source question that decides its severity is **explicitly unmeasured** rather than guessed.
>
> **Last updated:** 2026-09-05 (Planner) — ⭐ **OWNER DECISION `D31`: SMS SENDING STAYS OFF, PERMANENTLY. `GV-5` IS PARKED 🚫, FEATURE C BECOMES A DELETION (`PHN-4` 📋), AND THREE READ-SURFACE ROWS SURVIVE UNTOUCHED.** The owner was asked whether SMS *sending* is ever meant to be enabled and answered **no — replies stay off**. Filed as **`D31`** in punch list §7 (**verified free before use**: `D28` is the wait-then-play queue, `D29` the knob geometry, `D30` the page-reload decision; `git grep` for `D31` and `D32`…`D39` returns zero repo-wide). ⭐ **THE DECISION REMOVES WORK RATHER THAN ADDING IT** — the second in three days to do so, after `D30`. **`GV-5` is parked, not closed**, under the new 🚫 status above: its own punch-list cell said it *"is the row that unblocks ever turning send on"*, and that was its whole value. ⚠ **Send was ALREADY dead behind two independent gates, and the second is why a flag flip was never going to work:** `SendEnabled` is `false` in **both** `src/Radio.Web/appsettings.json:21` and `appsettings.Production.json:6`, **and** `SendSmsRequest` (`src/Radio.Web/Models/ApiModels.cs:1186`) omits the server's required `ToNumber` — which appears **nowhere** in `src/` or `tests/` — so flipping the flag yields `400 invalid_number` on **every** send. **`D31` ratifies a state send has always been in; it breaks nothing.** ⭐ **Designer had already conceded the outcome and nobody read it as a decision.** [`HANDOFF-phone-console-audio-and-canned-replies.md:582`](../design-handoffs/HANDOFF-phone-console-audio-and-canned-replies.md): *"Since `RotaryPhone:Gv:SendEnabled` is `false` today, **3a is the state this feature actually ships in.**"* Tier 3a is the amber **`Replies are turned off.`** pill. `D31` also answers that handoff's open **Q3**: the pill is the finished state, not a placeholder. **🆕 `PHN-4` 📋 — Feature C re-scoped from a 2–3 d feature to a ~0.5 d cleanup.** Delete the composer, the recipient field, `_composingNew`/`StartNew`/`CancelNew`/`_recipient`, the draft path, `New message`, and the compose CSS; render the tier-3a pill unconditionally, which also closes UAT **F-3**. ⭐ **It takes the repo's only `data-keyboard` consumer to zero** (`PhoneTextsPanel.razor:122`; `wwwroot/js/virtual-keyboard.js:328` is the reader), so the keyboard's numeric branch loses its last caller — a real simplification the fixer should decide about deliberately rather than orphan. 🔵 **THE ID IS A PLANNER JUDGEMENT AWAITING OWNER RATIFICATION.** `PHN-4` was a token in **exactly two places**, both in the punch list, that **never had a row** — `git log -S "PHN-4"` shows it arrived undefined in that file's first commit (`dfa7af83`). It was **adopted, not minted anew**: the §9 traceability row maps the canned-replies handoff to `PHN-1…PHN-4`, `PHN-3` is explicitly Feature B, and `PHN-5` was minted past it. Minting a parallel id was **rejected on the record** — it would leave `PHN-4` undefined forever *and* add a second id for one feature. The `D26` tie-breaker (*where is the number cited from*) points the same way: `PHN-4` is cited from no ADR and no plan, only from two lines this commit corrects. ⚠ **THREE PREMISES IN THE SCOPING BRIEF DID NOT SURVIVE VERIFICATION AND THE EDITS WERE NOT FORCED.** (1) **The dead CSS is `design-system.css:5916-5934`, NOT `5842-5859`.** That cited range is **live** — `.skeleton-feed-chip`, `.msg-list`, `.msg-bubble`, referenced from `MessageBubble.razor:8`, `PhoneTextsPanel.razor:36`/`:53`/`:131`/`:154` and `PhoneMessagesPanel.razor:580`. **Deleting it would break every message bubble and both loading skeletons.** And within the correct block, **`.texts-compose` (`:5928-5933`) must SURVIVE** — it wraps the degraded pill at `PhoneTextsPanel.razor:275` that this row keeps. (2) **The segment counter and the `＋ New` button DO NOT EXIST** — no character/segment count anywhere in `src/Radio.Web/Components/`, and `＋ New` is cited to the design spec, never built (the only affordance is `New message` at `:177`). **A cleanup list containing two phantoms reads as incomplete when it is done.** (3) **"`CanReply` is 0 matches repo-wide" is true of *code*, not the repo** — zero in `src/` and `tests/`, but **46 occurrences across `docs/` and `design/`**; the substance (nothing is implemented) holds, the scope of the claim did not. **Also: "three of six gate branches unimplementable" is two, strictly** — branches **1** (`!ThreadIsRepliable`, needs the absent `GvCounterparty`) and **3b** (`_serverSendDark`, needs a `409 send_disabled` read that `GvBridgeSendService` cannot perform — seven string literals, none an error code, only `429` inspected). **Branch 2's *symbol* is absent but its *state* already renders at `PhoneTextsPanel.razor:61`** — a rename, not machinery. ✅ **THE FOUR GV DISPOSITIONS, EACH ARGUED FROM ITS OWN CONTENT RATHER THAN FROM ADJACENCY.** **`GV-6` survives untouched** — mark-read is a **different flag** (`RotaryPhone:Gv:MarkReadEnabled`) on **different routes** with **different codes**, and `GvBridgeApiService.cs:131` calls it *"distinct"* in its own words; marking a thread read is not replying to it. **`GV-7` is RE-SCOPED, not parked, and that is what keeps it shippable** — its display half is pure read surface, and it **never needed `GV-5`'s classifier**: rendering a 36-char identifier is a layout question, not a repliability one, so parking `GV-5` strands nothing. Its send-side gate is deleted and UAT **F-3** moves to `PHN-4`. **`GV-9` survives untouched** — CSS overflow, a 20px list-alignment jump, and a thread-list `== null` guard, none of them send. ⚠ **One ordering note:** `PhoneTextsPanel.razor:175-177` puts a send-gated `New message` button **inside the empty-state block `GV-9` hardens**, and `PHN-4` deletes it — claim them in either order, **not concurrently**. **`GV-10` is strengthened in argument and deliberately NOT promoted** — if the console can only read texts, rendering the whole body is the feature, and the honest-sentence test fires; **but the row is unproven**, and promoting a hypothesis is the failure `AUD-6`'s parked row records. **Its priority within P2 goes from lowest of the three to highest**, and its one confirming `curl` should run before anything else in the GV set. ⚠ **`design/FUTURE-WORK.md` § *Phone-number logging*: the P2 tier argument was TRUE OF FOUR ROWS AND APPLIED TO ALL SEVEN — corrected, with the original preserved.** It argued *"verified dead on a stock box"* from `PhoneIntegration:Enabled=false` gating `PhoneCallIntegrationService` (`:44`). **That chain cannot reach `src/Radio.Web/Services/Hub/PhoneHubService.cs:82`**, which logs `"Incoming call from {PhoneNumber}"` at **Information with a full unredacted number**: it is in **`Radio.Web`, a separate process**, its `StartAsync` (`:51`) reads **one** key — `RotaryPhone:HubUrl` (`:66`) — the word `Enabled` appears **nowhere in the file**, its only two guards are re-entrancy (`:53`, `:61`), and `Program.cs:652-653` starts it as a top-level statement inside no `if`, retrying forever. **No flag in this repo switches it off.** Whether it fires depends on RotaryPhone pushing `IncomingCall` — **not verifiable from this repo**, so the honest statement is *"we do not know it is dead"*, not *"it is live"*. ⭐ **The reusable half: this document already recorded, four paragraphs above the tier argument, that `Radio.Web` is outside the API's config — and the argument was still written as though one flag governed all seven rows.** A premise can be correctly recorded and still not carried three paragraphs down. 🆕 **The inventory is short by two, both `Radio.Web`:** **`GvTrunkApiService.cs:94`** logs a raw dialled number at **`LogError`** — **higher than the `:102` Warning line the gate argument leans on** — and `ContactResolutionService.cs:173` at Debug on the live `/phone` surface. So *"seven sites across five files"* is **nine across seven**. ⬆ **A one-command escalation is named** so the next person settles it: `grep -c 'Incoming call from' /opt/radio-console/logs/radio-*.txt`. 📝 **One trivial correction filed for whichever row next touches `GvBridgeSendService.cs`** — see § *Documented fast-follows*. **No source file was edited by this pass.**
>
> **Last updated:** 2026-09-05 (Builder) — ✅ **`OPS-7` MERGED as [#570](https://github.com/mmackelprang/RTest/pull/570), merge commit `47056cda`. The Production-config seed is now guarded per destination, and the defect was observed destroying a sentinel on real hardware before the fix was trusted.** ⭐ **THE ROW’S OWN HEADLINE WAS WRONG AND THAT IS THE MOST REUSABLE FINDING.** The row said the overwrite destroys `RotaryPhone:Gv:AuthKey`; measured, that key is on **no box** — `radio`’s web overlay is **75 bytes** of `MarkReadEnabled` (`sha 45dacf3d`, re-confirmed on hardware this cycle) and `grep -c AuthKey` returns 0 on both deployed overlays. What an affected box loses **today** is operator-authored config the repo cannot reconstruct; the `AuthKey` loss is **prospective**, real once `PHN-2`’s gate is set. The plan’s **`C-87` is WITHDRAWN**, not edited: it certified the row as *“accurate in every particular”* and so **ratified the error rather than catching it** — a claim of verification that performed none, since every other §5.1 bullet names a file that was opened and that one named the row. Row (#571), plan, code comment and `DEPLOYMENT.md` all corrected. ⚠ **The live check did NOT run `Deploy-ToLinux.ps1`.** Its WirePlumber block is parameterised by neither `-TargetPath` nor `-NoRestart`, so the seed block’s real text was extracted and executed alone against `radio` at a scratch path with real `ssh`/`scp` — **wireplumber’s `ActiveEnterTimestamp` still reads 2026-09-04 12:51:31**, proving it never cycled, and the appliance was handed back with both overlays byte-identical to baseline (sha **and** mtime), services `active` on `c61f927`, SDR on 97.7, muted at 0.1. ⭐ **Two reviewers, and each caught something the other did not:** an `ssh`-255 inversion where a dropped connection read as *“file absent”* and would have seeded **over** a present overlay (the probe now fails closed), and the `AuthKey` overclaim above. ⭐ **`C-89`’s “one instance” is FALSIFIED** — sweeping all 57 files under `deploy/` found `deploy-to-pi.sh` destroying **both** overlays on **every** run, now `OPS-8`. 🔓 **`OPS-9` UNBLOCKED** by this merge and claimable.
>
> **Last updated:** 2026-09-05 (Planner) — **Two small plans written: `TTS-11` 📋 and `OPS-7` 📋.** Both rows are defects, both were sized to the work rather than given the arc treatment — a 2,000-line plan for a 0.5 d fix is its own defect. ⭐ **THE HEADLINE IS THAT `TTS-11` WAS FILED FOR THREE LOGGING PATHS AND THERE ARE ELEVEN.** A sweep of every `Log*` call in the solution found eight more, and **the two worst were not among the three filed**: `AnnouncementService.cs:40` logs the announcement **untruncated** — every other site clips to 47 or 50 characters — and it is the shared entry point for both `NotificationsController` and phone-call announcements; and `SoundFlowMasterMixer.cs:101-103` logs `source.Name` from **generic mixer code that has no idea it is holding speech**. That second one reframes the row: the defect is not three lines that each chose to log text, it is **one property — `TTSEventSource.Name` is user content wearing a display name's clothes — plus a habit of logging payloads**, so any code that logs an audio source's name is a leak, now or later. ⚠ **Three line numbers in the record are stale and are corrected in the plans rather than in the punch list, which another pass holds** (`C-82`, `C-84`): the ducking argument is at **`AudioManager.cs:515`**, not `:501` — lines 499 and 501 are comment prose after `PHN-1f` and `PHN-2` both edited that method — and the whole-string line is **`TTSEventSource.cs:109`**, not `:92`, which is also wrong in the comment at `EventPlaybackServiceTests.cs:1218`. **The row's own hedge is what saved it:** it said *"quoted rather than trusted to the number"*, and the quote is how both were re-found. **Two sites were never filed at all** — a second `AudioManager` arm at `:523-525` (`C-83`, added by `PHN-1f`) and a second mixer site at `:117-119`. ⭐ **Decision on what replaces the content:** a hash prefix **plus** a length (`txt:9f2ab41c/142`) in the shape `GvMediaCache.MaskFor` already establishes; and for the four `.Name` sites, **drop the name and log `Type` + `Id`** — the mixer already logs `Id`, so `Name` is redundant there today. **This makes operator diagnosis better rather than worse**, which is what the row's warning was really asking for: today three sites truncate the same utterance at 50, 47 and not-at-all, so nobody can tell they are one event, and a stable token makes that chain traceable for the first time. ⚠ **The helper's doc must say it is a correlation token, NOT a confidentiality boundary** — announcement text has a small candidate space and a short utterance's hash is recoverable by enumeration. Claiming otherwise would be the fourth overclaiming comment `CLAUDE.md` § *Pre-Merge Review* exists to catch. ⚠ **`NeitherTheTextNorTheRawMediaIdReachesAnyLogLineThisSeamWrites` IS NOT WIDENED, and that is the deliberate answer to the trap that named it.** `TTSFactory` constructs its own `HttpClient`, so a real factory still cannot run offline and the harness **still** cannot observe the wider property; the plan drives the real `TTSEventSource`, `TTSFactory` and `SoundFlowMasterMixer` in new tests instead and leaves the honest name alone. **When a harness cannot observe a property, the fix is a harness that can, not a name that sounds like one.** **Every pin in both plans names its falsifying mutation and Builder must run it**, per the six consecutive cycles that each found a test passing against a deliberately broken implementation. ⚠ **`TTS-11` is estimated 1.5 d, not the 0.5 h on the punch list** — that figure was honest for three lines and the set is eleven. 🆕 **`OPS-7` carries a second defect in the same fourteen lines** (`C-88`): `:230`'s *"Remote file move failed!"* check reads a `$LASTEXITCODE` that `:222` has already overwritten, and since **both** `$configDir` values ship a seed file, `:221` is always true — so a genuine failure of the file move at `:217` is **always** masked and the message names the wrong step. **`OPS-7` got its own plan file rather than a plan-in-the-row because the fix is nine lines and the verification is not:** the obvious test is the one that can destroy the secret, so §3 uses the script's own `-TargetPath` against a scratch install path and **runs the pre-fix mutation first**, so the defect is observed rather than read. ⚠ **`-TargetPath` does not isolate everything** — the WirePlumber block at `:299-318` is parameterised by neither it nor `-NoRestart` and can cycle BT/audio on the box. **Swept for the same seed/copy shape elsewhere: one instance**, and the fix's exemplar (`Sync-WpRule`, `:268-297`, which has always guarded per destination) is forty lines below the bug in the same file. ⛔ **One thing deliberately NOT filed, because it needs an owner decision rather than a planner's judgement.** The same sweep found **four phone-number sites** — `PhoneContactLookupService.cs:62` logs a full unmasked number **and** the contact's name at Information, `:102` logs a full number at **Warning** (so it survives every log-level tightening including `LOG-11`'s), `:78`/`:96` at Debug, and `PhoneCallIntegrationService.cs:127` logs a caller name that falls back to the raw number. They are **not** folded into `TTS-11`: different data class (third-party PII, not household-authored content), different idiom (`PhoneContactLookupService.cs:87-90` **already masks**, three lines below `:78` which does not — so the fix there is *apply the local idiom consistently*, not *adopt the new helper*), and a different exposure profile because of the Warning-level line. They are recorded in `TTS-11` plan §6.1 and its Task 8 adds them to `design/FUTURE-WORK.md`. **Whether they become a row is the owner's call; the honest recommendation is yes, and `:102` at Warning is the strongest single argument.**
>
> **Last updated:** 2026-09-05 (Builder) — ✅ **`TTS-11` shipped as [#569](https://github.com/mmackelprang/RTest/pull/569). THE ROW WAS FILED FOR THREE LOG SITES, THE PLANNING SWEEP FOUND ELEVEN, AND THE PR CLOSES TWELVE.** ⭐ **The twelfth is the find of the cycle, and it is the row's own thesis coming true inside the row's own cycle.** `AudioController.cs:413` logged `GetActiveSources().Select(s => s.Name)` — and it is the **only site of the twelve at `Warning`**, so since `LOG-11` it reaches **journald as well as** the file sink, while every Info/Debug site the row was filed for reaches only the file. It is reachable because `SourcesController.cs:655` adds a TTS source to the mixer and **nothing ever removes it**, so the utterance sits in `_sources` for the process lifetime and any later `POST /api/audio/next` with no primary source active printed 47 characters of it. **Neither the punch list nor the planning sweep found it; an adversarial reviewer did, during the build** — which is the argument for briefing reviewers to falsify rather than assess. ⚠ **A comment claiming an improvement the code does not make shipped INSIDE the PR whose brief is comment accuracy.** Four places said the new `Id` *"lets an operator join a ducking line to the mixer line for the same source"*; enumerating all six `AddSource`/`RemoveSource` callers against all four `StartDuckingAsync` callers shows **no path emits both lines for the same source** — `AnnouncementService` and `EventPlaybackService` duck but never add, `SourcesController.PlayTTSEvent` adds but never ducks, and `EventPlaybackService.cs:14` **already said so in the tree**. The `Id` was kept (it is independently useful); only the justification was wrong. Recorded as the third instance of *"the plan specified something that cannot work in production"* in § *Dependency / ordering notes*, with the shared shape named. ⭐ **AND THE SEVENTH CONSECUTIVE CYCLE FOUND A TEST GREEN AGAINST A BROKEN IMPLEMENTATION.** `SoundFlowMasterMixerLogSafetyTests` asserted `Contains("TTS", line)`, which passes on the `Id` alone (`TTS-<guid>`) and so could not tell *logs Type* from *logs only Id* — proven by A/B: with `{SourceType}` deleted from both templates the old assertion passed **2/2**, the new one fails **1/1**. **Every pin's falsifying mutation was run and observed, not reasoned about.** ⚠ **`NeitherTheTextNorTheRawMediaIdReachesAnyLogLineThisSeamWrites` was NOT widened, deliberately** — `TTSFactory` still news up its own `HttpClient`, so that harness still cannot observe the wider property; the new tests drive the real types instead and the honest name stands. ⚠ **The lint could scan the WRONG SOURCE TREE and did.** `.claude/worktrees/` holds **eight** stale checkouts, each with its own `RadioConsole.sln`, and `FindRepositoryRoot()` walked up for that marker — a reviewer twice saw it report the **pre-fix** text of a line already fixed on disk. Hardened to take the outermost solution dir, reject any `worktrees` segment, and print the resolved root. **Nothing else in the suite is defended against this**, and any other test resolving a root by walking up for a marker has the same exposure. 🆕 **Two durable records filed that existed only in a chat transcript:** `dotnet test | tail` **swallows the exit code** — measured at exit `0` over five failures — now in `CLAUDE.md` § *Build & Test Commands*, at the point of use; and the plan-quality pattern above. ⛔ **The phone-number sites are filed, NOT fixed, and the inventory was WRONG** — **seven sites across five files, not four across two**: `PhoneCallClient.cs:128`, `PhoneHubService.cs:82` and `PbapApiService.cs:104` were missed because the sweep was scoped to `Radio.API`'s config and **`Radio.Web` is a separate service with its own sink**. In `design/FUTURE-WORK.md` § *Phone-number logging*, tiered **P2 with a hard gate** — the path is verified dead today (`PhoneIntegration:Enabled=false` ships in `appsettings.json`; its only consumer returns early), but it **must close before that flag ever ships `true`**, because `:102` is at `Warning` and no log-level tightening will contain it. ⚠ **On-box verification was NOT run** — the owner was running a hands-on `PHN-2` UAT on `radio`; plan §4.10 classes it a check, not a gate.
>
> **Last updated:** 2026-09-05 (Builder) — ✅ **`PHN-2` MERGED as [#566](https://github.com/mmackelprang/RTest/pull/566), merge commit `c61f9276`. THE LAST OPEN P0 ON THE GA PUNCH LIST IS CLOSED, and voicemail is ordinary console audio.** The `<audio>` element, `voicemail-player.js`'s player half and `GvBridgeApiService.GetVoicemailAudioUrl` went together; the transport is now a remote control for `POST /api/audio/events`; a console-playback chip lives in `.topbar-primary`; `GvMedia:Enabled` ships `true` in the tracked `appsettings.json`, which the deploy overwrites and therefore reaches every box. ⭐ **THE OWNER UAT IS NOT DONE AND THE ROW IS NOT SETTLED WITHOUT IT.** Merge was owner-authorised on review + green CI with the audible UAT to follow. **Nine `SOUND` items remain unverified** — audible at all, ducks the radio, follows mute, follows master volume, goes to the Cast device, doorbell preemption + clean ducking release, the wait is not mistaken for a broken button, seek repositions, elapsed time advances. Script: [plan § 3](../design/plans/PHN-2-retire-the-audio-element.md#3-owner-uat--feature-a), fifteen minutes at the cabinet. ⚠ **Pre-flight P3 is PRE-ANSWERED: a voicemail fetched, cached and played against the LIVE bridge with `GvMedia:AuthKey` empty, so the bridge's auth gate is OFF and P3 is a no-op today.** ⭐ **THREE HIGH DEFECTS, one per reviewer plus one from the browser.** (1) The muted pill and Unmute button were **dead code on the box** — they read `AudioStateStore.PlaybackState`, whose sole writer's only caller in the tree is a test, so the property is `null` forever in production. **The plan specified the wrong property**; the live `IsMuted`/`Volume` were adjacent. (2) The chip-label test asserted `Contains("Voicemail", …)` against a fixture label of `"Voicemail from Jane"`, so rendering **the sender** — the exact thing handoff §Cross-3 forbids, quoted directly above the assertion — left it green; it was the only test guarding that rule. (3) The speech-position test's comment claimed it proved the override "reachable" while `FakeTtsFactory` means `TTSEventSource` is never constructed. **All three verified by running the mutation.** That is three tests passing against deliberately broken implementations, caught rather than shipped. ⭐ **A MEDIUM found only by driving a real browser:** `.visually-hidden` is defined solely as `.skeleton .visually-hidden`, so the `role="status"` live region rendered as a **1202×24px block of visible body text** under the transcript. bUnit asserts markup, not computed style — no unit test could have seen it. ⚠ **The UAT also confirmed the REAL playback path runs, not the silent simulation:** the server reported `Completed` with `positionAtBroadcast: 00:00:21.577` on a 21-second recording; `PlaybackLoopAsync` would have reported completion at **zero**. That is a `PATH` result and **discharges no `SOUND` item**. 🆕 **`OPS-7` filed 📋** (the deploy's Production-config seed can destroy `RotaryPhone:Gv:AuthKey`) and **`FUTURE-WORK.md` §24 added** — re-expanding a collapsed voicemail row loses `_playbackId`, so the transport reads idle for audible playback and play restarts from the beginning; the chip still stops it, and the fix needs a `MediaId` on the wire, so it is the owner's call. **`PHN-1f`'s stale 🚧 row corrected to ✅ #564**, and `UI-6`'s three code citations fixed for lines this diff moved.
>
> **Last updated:** 2026-09-04 (Builder) — ✅ **`PHN-1e` MERGED as [#561](https://github.com/mmackelprang/RTest/pull/561), and the 🚫 it carried is cleared. Both blockers resolved, in OPPOSITE directions.** ⭐ **B1 cost no code at all.** Owner decision **`D30`** — *"If the page reloads mid-voicemail, the audio should fail. If the user wants to hear it they can replay."* — says the measured refresh behaviour is the **wanted** behaviour, so `AttendedPlaybackCircuitHandler` shipped **byte-for-byte as built**, with no grace period, no circuit-identity matching and no survival mechanism; the correction landed on ADR-029 §7.3's *reasoning* rather than on the branch. ⚠ **What fell with it is worth knowing before citing §7.3:** its worked example (circuit B is "already open" when A closes — the close strictly precedes the open), its retention-window claim (the 10 minutes covers *unexpected* disconnects only), and its self-description as *"the weakest of the three defences"* — the rule is **promoted** to the mechanism that implements `D30`, with the 300 s cap as the backstop behind **it**. ⭐ **B2 is the one that needed code, and it was found by the comment-accuracy reviewer rather than by any test.** ADR §7.5's `/sleep` rule never fired on the **30-minute idle timer** — the case §7.5's own motivating sentence names — because `idle-dimmer.js` reaches `/sleep` by `window.location.href` and deliberately calls nothing server-side, so `IsSleeping` is **false** there. Fixed with a **second edge** on the `ENC-6` seam, `SetSleepScreenVisibleAsync(true)`, beside the existing `EnterSleepAsync` hook. ⭐ **The predicate is the REPORT ITSELF, not a transition of `ConsoleWakeState` — and that is a pre-merge correction, not the original design.** Written the first way, the rule could be **suppressed by a stale flag**: `Sleep.razor`'s dispose report is best-effort behind a 2 s timeout and `MainLayout`'s corrective `false` is fire-and-forget, so losing both leaves the flag reading `true` while the console is awake, the next idle timeout is not a *change*, and the rule does not fire — §7.5's own failure produced by the rule meant to prevent it. **Still never polled** (no loop, no timer, and `WakeState` is not consulted at all). ⚠ **`ISleepService.SetSleepScreenVisible` became `SetSleepScreenVisibleAsync` and the stop is AWAITED**, on **C-49**'s own lesson — a `Radio.Core` signature change with one production call site. ⚠ **That false claim had propagated through FOUR documents** (ADR §7.5 → plan C-51 → the branch's own comment → the PR body), each restating the one before it, and **not one checked `idle-dimmer.js`**, which contradicts it in a comment written for the purpose. ⭐ **THE CAP IS NOW PROVED, NOT ASSUMED, AND IT HAD TO BE:** Amendment 2's argument that the network-drop path is unreachable *depends* on the 300 s cap firing, and the cap ships with this PR rather than existing on `main`. Mutation-tested — removing `ArmDurationCap` reds 2 tests, and keeping the timer while dropping its dispatched `StopAsync` reds the same 2, so the tests pin the **stop** and not merely the timer. **`D30` filed in [`docs/HANDOFF-GA-PUNCH-LIST.md`](../handoffs/HANDOFF-GA-PUNCH-LIST.md) §7**, which ADR-029 deliberately left for this cycle. **Two adversarial reviewers ran** (Copilot still out of quota) and they earned it a third cycle running. ⭐ **The sharpest finding was a behavioural defect in the day’s OWN fix, and it was found by attacking a comment rather than the code:** the sleep rule was written as *"stop when `ConsoleWakeState` leaves `Awake`"* and its remark claimed *"it cannot suppress a stop"* — it can, whenever `_isSleepScreenVisible` is left stale-`true` (both reports that would clear it are best-effort, and the tree says so in comments), because the next idle timeout is then not a *change*. The predicate is now **the report itself**. Also fixed: a **wedged stop that made the console UNWAKEABLE** (the sleep stop runs under the same `_lock` `WakeAsync` needs — now time-boxed, and the falsification **hangs** rather than failing), a cap timer callback that was a **process kill**, a circuit-open throw that could **strand the count so `D30`’s rule never fires again**, a missing upper clamp on `MaxPlaybackSeconds`, and **four tests that could not fail**. ⛔ **One defect deferred with the deferral logged** — `AudioStateStore.NotifyAsync` awaits only the last subscriber of a multicast delegate, pre-existing across all eleven events on that store; **PR 6 is its real deadline** and it wants a Planner row. ⚠ **`PHN-1f` does NOT become claimable** — it has no plan; its 🔒 clears only on a Planner pass. *Previous two entries preserved below.*

> **Last updated:** 2026-09-04 (Builder) — ⛔ **`PHN-1e` is 🚫 BLOCKED, not done. The branch is complete, green and pushed as [#561](https://github.com/mmackelprang/RTest/pull/561); it is NOT merged and must not be.** ⭐ **The reason is the one thing the plan said only the box could answer, and it resolved against the design.** Plan §0.3 **U3** predicted a browser refresh goes 1 → 2 → 1 and never touches zero. Measured twice on the appliance at `dd8e85ec`: with two tabs it is **2 → 1 → 2** — the close arrives BEFORE the open — so with a single browser it is **1 → 0 → 1** and the last-circuit backstop stops the playback at the zero. A 49-second voicemail died 7 seconds in, on a reload. ⚠ **This is ADR-level, not a code bug.** §7.3 replaced the owner-circuit rule specifically to survive refreshes, reasoning that the replacement circuit is *already open* when the old one closes. It is not. On a single-kiosk box — the normal state of this appliance — the last-circuit rule reproduces the exact failure it was written to remove, and reproduces it faster. The 10-minute `DisconnectedCircuitRetentionPeriod` never enters this path: it covers *unexpected* disconnects, while a reload sends a graceful close that disposes the circuit at once. ⭐ **Consequence worth the Planner's attention: as built, every reachable firing of this backstop is a false positive** — a graceful close fires immediately (usually a user who is still there), and an unexpected drop waits 10 minutes, by which time the 300 s cap has already stopped the audio. The plan's own instruction for this outcome was *"stop and re-plan, do not paper over it with a delay"*; that was followed, and no delay was added. ⚠ **A second, independent blocker from the review: §7.5's `/sleep` rule does not cover the idle timer**, which is the case §7.5 was written for. `idle-dimmer.js` navigates to `/sleep` *without* calling `SetSleepAsync`, by design, so the 30-minute idle path never reaches `SleepService.EnterSleepAsync` and lands the kiosk on a no-transport surface with a voicemail playing. **ADR §7.5 is itself wrong about this**, citing `idle-dimmer.js` line numbers that no longer exist — so it is a Planner correction. ✅ **What IS settled, so a re-plan need not re-litigate it:** **U1** — the payload survives the real `JsonHubProtocol` (the typed handler received it; `GET /current` and the hub agree on `"state":"Playing"` as a string), which is also what makes `PHN-1f`'s new state deployable without a lockstep Web build; **U2** — a singleton `CircuitHandler` does receive every circuit's callbacks (1 → 2 across two circuits), so Task 7's shape is right; **the max-duration cap works on real hardware** (cap 20 s vs a 42 s recording → stopped, with the WRN line in journald); and **the `/sleep` rule works for the path that reaches it** (Playing → sleep → Stopped, and waking does not resume). ⚠ **Review coverage was degraded again** — Copilot is still out of quota — so two adversarial reviewers ran with different briefs, as on `PHN-1d`. They earned it: **5 HIGH and 5 MEDIUM**, including that the cap's central justification comment is false (*both* event sources DO observe the token; a `CancelAfter` cap would be **worse** than the "changes nothing" the comment claims, leaving audio running while killing the transition that would have ended it), and that `EventPlaybackRegistrationTests` — named in a shipped comment as what keeps the eager-construction claim honest — fakes three of the four dependencies and says so itself. ⭐ **And one test in this row could not fail.** `ANaturalEndDisarmsTheDurationCap`, exactly as the plan specified it, passed **62/62 with the disarm deleted** — `ClaimTerminal` absorbs the late stop before it reaches the source, so the `StopCalls` assertion was pinning a different property. Rewritten to assert on the cap's own log line; now red under that mutation. **Two plan defects filed** in the Blocker section: that, and Task 12's scope gate contradicting Task 10c. *Previous entry preserved below.*
>
> **Last updated:** 2026-09-04 (Planner) — **`PHN-1e` queued 📋 and `PHN-1f` queued 🔒. ADR-029 PR 5 is now TWO PRs, so the arc is EIGHT, not seven.** Both rows are Planner's own text from [`PHN-1e` plan §6](../design/plans/PHN-1e-server-owned-state-and-the-queue.md), filed here verbatim; that §6 said ⛔ *"Not filed — `docs/BUILDER_QUEUE.md` is owned by another pass"*, and this is that pass. **The plan's copies are deleted and a pointer left in their place**, on the rule the last Planner entry wrote down: *two copies of a queue row is how a queue row drifts.* ⭐ **WHY THE SPLIT, BECAUSE IT IS A REAL STRUCTURAL CHANGE AND NOT A RE-ESTIMATE.** Owner decision `D28` moved the queue into PR 5; the combined scope re-derived at **5–6 d**, which is where the split came from — but **the split buys a review posture, not time.** `PHN-1e` is **wide and shallow**: three assemblies, and an in-tree exemplar for every piece of it. `PHN-1f` is **narrow and deep**: it changes a `Radio.Core` event contract on a shared audio service that already has a live subscriber, and two of its naive shapes are actively wrong (restore the radio to full volume mid-announcement; turn a stop into a preemption). That is the arc's own founding argument turned on itself — **do not bury the change most likely to make the room sound wrong inside a diff of plumbing.** ⚠ **`PHN-1f` DOES NOT BECOME CLAIMABLE WHEN `PHN-1e` MERGES.** It has **no plan**; `PHN-1e` §5 is its design input, complete but not a plan, and its 🔒 clears only when a Planner pass produces one. The row says so in its first sentence for that reason. ⭐ **AND ONE THING DELIBERATELY NOT FILED, which is the more useful half of this entry.** `PHN-1d`'s Builder proposed *"carry the priority on `DuckingStateChangedEventArgs`"* as its own row. **It is not one.** The `PHN-1e` planning pass absorbed it into `PHN-1f` — §5 Q4 concludes it is **not optional** there, because without it a ≥ 8 source ending while a sub-8 source continues produces no wake at all, and that it closes **both** of PR 4's residuals as a by-product. Filing it separately would have created a duplicate that two rows both claim. **Two ordering notes filed** in § *Dependency / ordering notes*: `PHN-1f` **before** PR 6 (`D28`'s own reasoning — the queue goes where its visibility goes), and `PHN-1f` is **where PR 4's fade-window residual closes** — with the deadline named honestly as *"before anything ever enables phone integration"* rather than *"before PR 6"*, because no row in this arc flips `PhoneIntegration:Enabled`. ⚠ **The § ordering note that said the arc is seven PRs is corrected in place**, with its previous sequence preserved — it listed PR 5 as one item and is the note a reader would have trusted. **Three punch-list rows filed in the same pass, all from `PHN-1d`'s Builder or from today's owner report:** **`TTS-11`** (§4.4) — `AudioManager`'s ducking-started line logs `TriggeringSource?.Name`, which for speech is the SMS body, and it is a **second independent path** to the defect `design/FUTURE-WORK.md` § *TTS seam* item 5 already has; **`TEST-8`** (§4.6) — `NotificationsController`'s `Priority ?? 8` is exercised by **zero** tests, and it is the coupling that decides whether `PHN-1d` preempts at all; and **`ENC-21`** (§3.5) — ✅ the owner's reversed knobs, **fixed with no code change and no deploy.** ⚠ **`ENC-8`'s field count was wrong and is corrected**: *"all 24 fields × 4 encoders"* → **11 per encoder = 44, plus `steps_per_detent` = 45 compared**, counted off `RotaryEncoderConfigVerifier.Compare`. ⚠ **`D28`'s register entry is amended, not rewritten**: it says the queue *"ships in PR 5, not PR 4"*, and PR 5 is now two PRs — it ships in **PR 5b, `PHN-1f`**.
>
> **Prior entry — 2026-09-04 (Builder):** **`PHN-1d` shipped ✅ as [#558](https://github.com/mmackelprang/RTest/pull/558). ADR-029 PR 4 is in: priority stops being decorative.** `DuckingService` now announces **every source that joins the ducking set**, and `EventPlaybackService` stops attended playback when a source starts at or above `GvMedia:PreemptAtPriority` (8) — the key's first reader in its life, and the first load-bearing read of `GetPriority` in this system. ⭐ **Verified on the box, not deferred:** a 29.9 s voicemail was stopped mid-play by a doorbell posted to `/api/notifications/announce` at its default priority 8; a priority-5 announcement mixed with it instead; and a playback posted at `priority: 8` did **not** stop itself. Exactly one preemption warning across all three, which is the evidence for the latter two. The file sink also proves the two things the plan said only the box could — `activeEvents=2` (a second concurrent source now raises at all) and `Ducking ended: volume restored` after each preemption. ⚠ **THE ARC'S REVIEW COVERAGE IS DEGRADED AND THIS ROW COMPENSATED FOR IT.** The automated GitHub reviewer is out of quota and did not run (it errored on #556 too), so this PR was given **two** adversarial reviewers with different briefs rather than one. They earned it: between them they found a real behavioural defect and **five wrong *reasons*** — the `CLAUDE.md` § Pre-Merge Review class, five more instances, on a PR written specifically to avoid it. ⭐ **The defect worth remembering: `DuckingService` raises its TRANSITION event AFTER awaiting the attack fade**, so a stop for that same source landing inside that ~100 ms window deletes its priority override first and a *synchronous* `GetPriority` still answers the category default 8 — an announcement that explicitly claimed 3 would preempt. Unreachable while `PhoneIntegration:Enabled` is false; reachable the moment this arc flips it. Guarded by rejecting a start raise whose `ActiveEventCount` is 0, which is that race's signature and never a healthy start. ⭐ **And the headline correction: `PreemptAtPriority`'s whole "safe to lower, trap to raise" argument named a mechanism no live path uses.** All four `StartDuckingAsync` call sites call `SetPriority` first, so `GetPriority`'s category-default fallback never answers a start raise. The conclusion survives; the real reason is **`NotificationsController.Announce`'s `request.Priority ?? 8`** — that is where every doorbell's 8 comes from, and **it is pinned by no test anywhere**: change it to `?? 5` and preemption silently stops with nothing red. Worth a row. ⭐ **Both gaps this PR had DECLARED are now closed**, which is the part to copy: the `_gate` serialisation and the synchronous priority read were each shipped as "no test catches this" and each now has one that reds under its own mutation — a `PlayGate` seam asserting *ordering* rather than counting, and a fake that records *which thread* called `GetPriority`. ⚠ **`AudioManager.OnDuckingStateChanged` logs the TTS utterance at Information** (`AudioManager.cs:501` logs `TriggeringSource?.Name`, which for speech is the SMS body). Pre-existing, observed live during UAT, **not fixed here** — out of this row's file list and it changes an operator-facing line. Worth a row. ⚠ **The mirror direction is still PR 5's** per owner decision `D28`, and today's mixing is pinned by `APlaybackStartedUnderAHigherPrioritySourceStillMixes_TODAY` — **update that assertion when you build the queue, do not delete it.** ⚠ **`PHN-1c`'s review had moved the ground under the plan**: `TearDownAsync` no longer does its own teardown and *is* reachable outside `_gate`, so Task 5 was re-planned rather than pasted; and `Current` now RETAINS the terminal snapshot, so every `Assert.Null(service.Current)` the plan prescribed would have been wrong. Running §0.3's re-check list first is what caught both.
>
> **Prior entry — 2026-09-04 (Planner):** — **`PHN-1d` queued 📋: ADR-029 PR 4, and its dependency is already met, so it is claimable the moment a Builder reads this.** Plan at [`design/plans/PHN-1d-ducking-priority-load-bearing.md`](../design/plans/PHN-1d-ducking-priority-load-bearing.md), **restored into the repo today from a staging path outside it.** It was finished while the `PHN-1c` Builder cycle held the working tree on another branch — which is also why the plan carried its own copy of this row in a §6 rather than editing this file. **That row now lives here and the plan's copy is deleted, with a pointer left in its place: two copies of a queue row is how a queue row drifts.** ⭐ **`PHN-1c` merged the same day as [#556](https://github.com/mmackelprang/RTest/pull/556) (`b77ffe12`), so `PHN-1d`'s *Depends on* column says ✅ MET and *claimable now* in those words** rather than leaving the next reader to infer it from a ✅ four rows up. ⭐ **THE OWNER DECISION THE PLAN WAS CARRYING IS NOW FILED, AND IT NEEDED A DIFFERENT NUMBER THAN THE ONE PROPOSED.** C-46 — *when the user presses play while something more important is already talking, it should **wait and then play**: not mix, and not fail* — is punch-list **`D28`**. The plan proposed `D27`, which is **wrong and already taken** by the `prefers-reduced-motion` decision of 2026-09-02. **The mirror direction ships in PR 5, not PR 4**, on the owner's own reasoning turned back on the queue: he rejected refusing because *"press play, get an error, nothing happens"* is the punch list's tier (b) shape, and **a waiting state nobody can see is that same complaint for longer** — visibility is PR 5's `/hubs/audio` broadcast plus PR 6's chip, so the queue goes where its visibility goes. PR 4 pins today's mixing as a characterization test instead, so PR 5's queue arrives as an edited assertion rather than a silent behavioural shift. ⚠ **`INTEGRATIONS.md:566` is now cited BY CONTENT here and in the plan, because the line number has been wrong in three successive documents.** Three merged plans instruct *"do not touch `INTEGRATIONS.md:566`"*; **`:566` is a code fence in the RotaryPhone hub runbook and has never held the ducking claim.** The claim was at `:932` before #556 — and the banner immediately below this one, written the same day, records its new position as `:980`, which is **also wrong**: `:980` is inside a Python example, and the claim is at **`:997`** at `b77ffe12`. **A number that is wrong three times running is a citation-format defect, not three typos.** Both places now quote the sentence and name the file, with a note saying why the number was dropped. ⚠ **THE PUNCH LIST'S §7 DECISION REGISTER WAS MISSING TWO OF ITS OWN ANSWERS AND DOUBLE-BOOKING A THIRD.** §7 describes itself as *"no longer a list of questions — it is a record of answers"*; it was short two. **`D6`** (tone is out in full — cited as CLOSED in that document's own header since 2026-08-19) and **`D27`** (`prefers-reduced-motion` keeps the shipped sweeping ring) were both referenced in the header and, for `D27`, in the §6 parked table — and **neither had a register entry at all.** Both are filed. **`D26` was carrying two unrelated decisions**: the straight-sided knobs (2026-09-02, Designer Rev 5 §9.5) and the eSpeak removal (2026-09-03, `TTS-9`). **The knobs decision is renumbered `D29` and the eSpeak one keeps `D26`** — because the eSpeak number is cited from [ADR-029](../../docs/decisions/2026-08-03-gv-audio-through-engine.md) and `design/CONFIGURATION.md`, and an ADR citation is the one that must not be allowed to rot. Every file that used the old number keeps it greppable next to the new one. ⚠ **§9's P1 tier count is corrected 37 → 38 listed; *34 open* was right by coincidence and is unchanged.** `XR-1` is ✅ resolved by `D17` but was being counted open, and `XR-6` (new 2026-09-03) was absent from the cell entirely — the two errors cancelled exactly. The full arithmetic is in the PR description so it can be checked rather than trusted.
>
> **Prior entry — 2026-09-04 (Builder):** **`PHN-1c` shipped ✅ as [#556](https://github.com/mmackelprang/RTest/pull/556). ADR-029 PR 3 is in: `EventPlaybackService`, the six `/api/audio/events` routes, and both arms. This is the first PR of the phone arc a user can reach.** ⭐ **The find of the cycle is a test that could not fail.** The deadlock invariant — `PlaybackCompleted` is raised *synchronously* from inside `StopCoreAsync`, which `TearDownAsync` calls **while `_gate` is held**, so an `OnSourceCompleted` that waited on `_gate` deadlocks the appliance on every user stop — was documented in two places and **tested nowhere**, because the test fake never raised on `StopAsync`. Proven in both directions: with the fake fixed and the deadlock injected the run **hung and was killed at 90 s**; with the old silent fake and *the same deadlock present*, **39/39 passed in 3 seconds**. ⚠ **A resource leak found by reading committed code, not plan text:** `TearDownAsync` could only release a source the playback already *owned*, which it did not for the whole of acquisition — so a stop mid-fetch released nothing and the finished source was dropped undisposed (on the RemoteMedia arm, an open `FileStream` that also blocks `GvMediaCache`'s evictor on Windows). Fixed with single-owner handover (`TryAdopt`/`ClaimSourceForRelease`); the adjacent ducking→play window is **closed**, not argued benign, because PR 4's preemption lands on it. ⚠ **The plan contradicted itself and Task 9 was the correct half:** `Current` now **RETAINS** the terminal snapshot, because the `202` shape leaves no response to carry an acquisition failure — so `204` means *"nothing started since boot"*, not *"nothing playing"*, and a transport call against a just-completed id answers **409, not 404**. Ten tests failed on this before it was spotted; `IEventPlaybackService.Current` carries a `<remarks>` so the shipped summary did not silently become false. **PR 5 must know: seed `AudioStateStore` from `/current` reading `state`, not nullness.** ⚠ **Three plan defects worth not rediscovering.** (1) The plan's engine check used `Enum.TryParse` alone — which **accepts numeric strings**, and `TTSEngine` is numbered from 1, so `engine: "0"` would have passed validation and thrown later; `Enum.IsDefined` is required and is proven at the route. (2) The plan's C-25 fixture used `Speed`/`Pitch` of `1.0f`, **identical to `TTSParameters`' own initializers**, so it would have passed against the exact bug it exists to catch; it now uses `1.15f`/`0.85f` and was falsified. (3) Task 13's gate 1 (`grep "AddSource"` must be 0) **contradicts Task 4's own prescribed comment** — the substantive gate is *no call site*, and there is none. ⚠ **`TTS-9` had made parts of this row false and the row is now corrected in place:** the eSpeak argument-injection item is **discharged, not re-filed** (`GenerateESpeakAsync` no longer exists; filing a hole that does not exist costs a future session a cycle), and the `TTSParameters` trap is **two fields wide, not four** — `Engine`/`Voice` are nullable since #548, only `Speed`/`Pitch` still pin. The surviving class question is **`SEC-5`** and belongs to Planner. ⚠ **`INTEGRATIONS.md:566` does not exist as three merged plans claim** — `:566` is a code fence; the ducking-priority claim PR 4 owns was at `:932` and this PR's own insertion moved it to `:980`. **Cite it by content, never by line number.** ⚠ **A real residual filed, not fixed:** the *real* `TTSFactory` and `TTSEventSource` log the utterance — one of them **in full** — and since `LOG-11` that is private SMS text at rest in the log file. The seam itself is clean; `design/FUTURE-WORK.md` § *TTS seam* item 5 has it. **UAT was live, not claimed:** 202 `Preparing` → `Failed`/`MediaTransport` through `GET /current` with no network, all four 400s returning **named** reasons, and the raw media id appearing in **no** log line — only the mask `gvm:3886337d`. **Not verified and not claimed: that a voicemail is audible.** That needs the box and is PR 6's, along with `./data/gvmedia` writability, which is **re-carried** because `GvMedia:Enabled` still ships `false`.
>
> **Prior entry — 2026-09-03 (Builder):** **`ENC-20` shipped ✅ as [#555](https://github.com/mmackelprang/RTest/pull/555). The first defects the owner found with his own hand on the panel — and one of them was a safety justification whose arithmetic was wrong by a factor of two.** ⭐ **`ENC-17`'s harness paid for itself on its first real job.** It measured **4 volume points per detent before and 1 after**, and a per-event clamp of **12 points before and 4 after** — the first points-per-detent figures in this repo that came from a measurement rather than from arithmetic. Every prior encoder row reasoned about this number; the owner's report is what that cost. ⚠ **The wrong claim, so nobody re-derives it as new:** `RotaryEncoderConfigDefaults` promised *"a maximum slew of 6 points per 80 ms"* and *"silence to full takes at least 1.33 seconds"*. Real figures: **12 points**, **0.67 s**, and **0.33 s** at the fastest rate tier 2 actually fires at. It was **not a typo** — handoff §5.4's table computes points as `multiplier × 2`, true only at `step_size 1`, and **`ENC-11` [#509](https://github.com/mmackelprang/RTest/pull/509) shipped `step: 2` while inheriting that justification**. Code and spec disagreed from that commit onward and nothing mechanical noticed. ⚠ **Two corrections now recorded wherever the claim lived** (code, handoff Rev 8, punch list, `HANDOFF-NEXT-SESSION`, `INTEGRATIONS.md`, the harness, the tests): **a tier threshold is a maximum interval, not the rate the user turns at**, so no rate-based floor follows from it — the honest bound is points **per detent**, and any figure in seconds must name the spin rate it assumes. ⚠ **The boot window is now strictly *safer*, not merely nicer:** a factory `×50` event was clamped to 12 points and is now clamped to 4. `VolumeClampUnverified` stayed at `2` and thereby *tightened* — it bounded 4 points, it now bounds 2. **Do not raise it to 4 to "match" the new clamp**; that would equal the normal clamp and destroy the tightening while still being classified, reported and tested. ⚠ **The dim-wake fix is NOT an `ENC-6` regression** — `ENC-6` owns the `/sleep` model at the **30-minute** boundary; this was the separate **5-minute** dim, which it correctly never touched. Encoder input is a SignalR push and **never becomes a DOM event**, so `idle-dimmer.js` could not see it. The input is **not consumed** (deliberately unlike ENC-6 Rule 1), and the two stay separate **by construction**: `Sleep.razor` is on `EmptyLayout`, so `MainLayout` is not mounted on `/sleep`. ⚠ **A UAT-instrument trap worth not rediscovering:** wrapping `window.radioSleepManager.wake` to count calls records **nothing** if any encoder input happened earlier in the page's life — Blazor caches the resolved JS function on first `InvokeVoidAsync`, so a later wrapper is never reached. The first run showed an empty log against a screen that had visibly undimmed. Reload, wrap, *then* turn. ⭐ **The harness also under-reported the real knob by exactly 2× until this row**, because `turn 0 1` emits one *unit* while VOLUME's `step_size` was 2 — and its own docstring claimed the designed config used `step_size 1`. A mechanical instrument existed and still missed the defect a hand found in seconds. Verified on `radio` at `6b2e580`: read-back `Configured` with **0 fields disagreeing**, `flash = MatchesCurrentDesign`, and the real encoder rebound with no harness residue.
>
> **Prior entry — 2026-09-03 (Builder):** **`TTS-9` shipped ✅ as [#548](https://github.com/mmackelprang/RTest/pull/548). eSpeak is gone, and with it `SEC-4`, `TTS-7` and the root of `TTS-3`.** The owner chose removal over remediating `SEC-4` in place: comparable effort, three rows closed instead of one guarded. `GenerateESpeakAsync` — the `$"-v {voice} …"` interpolation reachable **unauthenticated** and capable of an arbitrary file write via `-w <path>` — no longer exists, along with `IsESpeakAvailable`, `GetESpeakVoicesAsync`, the `TTSEngine.ESpeak` member and `TTSOptions.ESpeakPath`. **`O11` is recorded as DISCHARGED, not deleted**, because it is the record of a hazard that existed and how it was retired. ⚠ **Three things a future session must not rediscover as bugs.** (1) **There is now no TTS at all without network** — eSpeak was the only `IsOffline` engine. Accepted trade-off, owner decision `D26`: announcements are smart-home events, so if the network is down the events are not arriving either. (2) **The eSpeak defaults did NOT become Google.** Several were defaults *precisely because* eSpeak needed no API key, so substituting a cloud engine would have converted them into defaults that fail with no key configured. `TTS:DefaultEngine` / `DefaultVoice` are now **empty**, and an unset or unknown value **throws naming the valid set** — explicit selection over a silent substitution. `ParseEngine`'s silent ESpeak fallback (the `TTS-1` failure shape: the console announces nothing and reports success) now throws as well. (3) ⚠ **The enum is deliberately numbered `{ Google = 1, Azure = 2 }` — do not renumber it from 0.** `ESpeak` was the zero value; letting the remaining members renumber would make `default(TTSEngine)` silently equal `Google`, a cloud engine reached by accident rather than by choice. `TTSParameters.Engine` is now `TTSEngine?` so "unspecified" is representable and resolved once — which is the cleanup **ADR-029 §9.3 had already flagged as "the root cause"**, so **`PHN-1c` branches cut before 2026-09-03 must rebase onto it.** A regression test pins the numbering: `Assert.False(Enum.IsDefined(default(TTSEngine)))`. ⚠ **The stored `TTS:LastEngine = "ESpeak"` was left in place deliberately and needs no migration** — it is a `string` with **zero readers**, and nothing parses it into a `TTSEngine`, so it binds harmlessly. Verified on the box rather than assumed: startup clean, Settings page clean, `tts:eSpeakPath` now orphaned and inert. ⭐ **One new row, `SEC-5`, found by this cycle's own pre-merge pass and not by the reviewer:** `BuildAzureSsml` interpolated the caller-supplied voice id raw into `<voice name='{voice}'>` while carefully escaping the *text* one line below, so the **same unauthenticated route** could break out of the single-quoted attribute with `engine=Azure`. The one-line escape shipped here — **falsified before being trusted**: reverting it makes the new test fail with `</voice><voice` present in the rendered document. **The allow-list decision is `SEC-5` and belongs to Planner.** `SEC-4` closed the *instance*, not the *class*, and the very next engine having the same defect shape is the evidence. Deployed and verified on `radio` at `5e571b8`: the engines endpoint lists only Google and Azure, and a Google announcement was confirmed **in the file sink** — not by its `200`, which proves nothing while `TTS-2` remains open by design. ——— **Appended 2026-09-03 by the tracking audit, because the entry above does not carry these and a reader stops at the newest banner.** ⚠ **The encoder arc is COMPLETE — all 12 encoder P0s have shipped**, so no `ENC-*` row below is claimable as new work; `ENC-17` (input injection via `/dev/uhid`), `ENC-18` (the `ENC-0` presence seam) and `ENC-19` (the firmware re-flash check) are P1 follow-ups, not part of the arc. **P0 remaining is 2, both in the phone arc** — `PHN-1` (PRs 3-7 of seven) and `PHN-2`; **`PHN-1c` is the claimable row.** ⚠ **`ENC-15`'s gate FAILED, so panel blanking is withdrawn permanently — do not reinstate it.** ⚠ **Roughly half of every encoder row's UAT could not be run** (there is no software path to inject encoder input); every row recorded that as an uncovered gap rather than a pass, which is why `ENC-17` exists. ⚠ **"0 warnings" has never been true of this tree, and the number depends on the command.** `dotnet build RadioConsole.sln -c Release --no-incremental` produces **53** `IDE0011` warnings across **15** files — which **confirms** the figure this banner has carried, measured 2026-09-03 at `5e571b88`. ⚠ **Without `--no-incremental` the same commit reports 30 across 13**, because MSBuild skips up-to-date projects and does not re-emit their analyzer warnings — so always quote the number with the command. All 53 are deliberately exempted from warnings-as-errors at `Directory.Build.props:6-7`; a warning of any other class still fails the build. **The honest local test gate is "adds no new failures", not "zero failures"**: four `SrcVariableResamplerTests` fail on every Windows dev machine because the native library is `libsamplerate.so.0`. See punch list `TEST-5` / `TEST-6`.
>
> **Prior entry — 2026-09-02 (Builder):** **`ENC-6` shipped ✅ as [#539](https://github.com/mmackelprang/RTest/pull/539). The knobs no longer act on a screen showing a clock.** Sleep is now three states — `Awake` / `Ambient` / `Standby` — derived from `IsSleeping` plus a new `IsSleepScreenVisible` that `Sleep.razor` reports about itself through `POST /api/system/sleep-screen`. That single change also collapses the two `/sleep` states into one: reached by the 30-minute idle timer the server previously knew **nothing at all**, so every knob acted normally and invisibly overnight. ⚠ **The blanking half did NOT ship and must not be reinstated** — `ENC-15`'s gate failed on the box. ⚠ **The plan's `_currentValuePublishers` literal was wrong and would have shipped the exact bug its own test exists to catch.** It spelled the **pre-`ENC-5`** order `[Volume, Tuning, Source, Viz]`; the merged tables are `[Volume, Source, Viz, Tuning]`, so following it verbatim would have put a TUNING readout on the SOURCE band. Worse, **the plan's four-array guard would not have caught it** — it asserted only `card.EncoderIndex`, which every publisher threads through from its own parameter, so it reads correctly no matter which publisher ran. Pre-merge review caught that; the test now pins the **label** per index and was falsified against the plan's ordering (3 of 4 fail) before being reverted. ⚠ **Two more plan/tree mismatches worth carrying forward:** `SystemControllerTests` is an `IClassFixture<CustomWebApplicationFactory<Program>>` HTTP class, not the unit class the plan assumed — its `CreateController`/`CreateSleepService` helpers do not exist — and **"0 warnings" has never been true of this tree**: `main` builds with **53** pre-existing `IDE0011` warnings across 15 files. The warning set was captured before and after and is byte-identical, so the honest gate is "adds no warnings", not "zero". ⚠ **Recorded as follow-up, not fixed:** `IsSleepScreenVisible` lives in memory on `radio-api`, so an API restart while the kiosk sits on `/sleep` silently reinstates this row's own headline defect until something re-renders — and **every deploy restarts `radio-api`**. `design/FUTURE-WORK.md` §7 carries it with the mechanism that closes it; `SetSleepScreenVisible` was made edge-triggered on this row specifically so that heartbeat cannot wipe an in-flight wake claim.
>
> **Prior entry — 2026-09-02 (Builder):** **`ENC-7` shipped ✅ as [#541](https://github.com/mmackelprang/RTest/pull/541). The encoder remap is COMPLETE: `0 = VOLUME · 1 = SOURCE · 2 = PRESETS · 3 = TUNING`**, matching the escutcheon and what `ENC-11` has pushed to the device since #509. Verified live on the appliance — `GET /api/integrations/encoder/mapping` read `"Cycle visualization mode"` for index 2 before the deploy and `"Preview a saved preset"` after, and the Settings page's *“does not match the cabinet”* banner is now empty. ⭐ **`ENC-5`'s five shared artefacts were consumed UNCHANGED** — the seven-row window and the `SelectorNotice` phase it built speculatively both worked as delivered, and the two new overlay tests passed against the shipped component with no edits. ⚠ **Four defects worth not rediscovering.** **(1)** `EncoderLongPressGesture` raises `HoldStarted` on the **press-down edge**, not at the 300 ms ring threshold — so publishing a hold card for a selector knob replaced the 440 px overlay on *every* press until the press resolved. A hold phase is not a selector phase; index 2 now publishes the start edge only, and only while the list is not already up. **(2)** `.encoder-hud-ring` lived **inside** `EncoderHud`'s volume branch, so a PRESETS hold card — which carries no volume — would have drawn no ring at all **with a fully green suite**. Same class as `ENC-5`'s `IsKnownPhase` trap and `ENC-8`'s undeserializable page. **(3)** ⛔ **`VisualizationModeService` now has NO WRITER.** Removing the router's dependency removed the last caller of `CycleMode`/`ToggleEnabled`, so `ModeChanged` cannot fire and the `VisualizationModeChanged` broadcast plus `VisualizerPanel`'s subscription are unreachable. **The plan's claim that the on-screen picker and a System Config dropdown drive that service is FALSE** — `VisualizerPanel.SelectMode` mutates a private Web enum and saves a preference, and that Settings tab is FFT size / smoothing / peak-hold with no mode dropdown. The capability survives on the picker; the cross-circuit sync does not, and the knob was the only thing that ever produced it. Nothing was deleted — recorded in `FUTURE-WORK` §17 as **`ENC-9`'s to resolve**, which makes `ENC-9` (P1, still unqueued) more load-bearing than the plan assumed. **(4)** `RadioPreset.GetDefaultName` formats `{frequency:F1}` while `RadioPreset.Frequency` holds **hertz**, so any caller letting it generate a name gets `FM - 101500000.0`; `AddPresetAsync` reaches it on any blank name. Logged, not fixed — shipped `public static` with other callers. ⚠ **The plan was also wrong that there are 7 preset slots** — `MaxPresets` is 50 globally, there is no `SlotNumber` anywhere, and the ordinal is re-derived per request; “never overwrites” is free by construction. ⭐ **The `MEMORY → PRESETS` rename is a DECLARED deviation** from [`HANDOFF-saved-station-display.md`](../design-handoffs/HANDOFF-saved-station-display.md), now recorded in a fourth place — a note at the head of that handoff itself. **Polisher must not revert it.** ⚠ **UAT gap, declared not hand-waved:** Test Plan sections A–H need a hand on the physical knobs and no agent can inject a HID report (`cafe:4005` is hidraw-only with no evdev node, there is no encoder-event seam in the API, and `/dev/uhid` needs root). **C4 — recall from Bluetooth, the plan's own highest-weighted check — is therefore unverified on hardware** and is the first thing to try by hand.
>
> **Prior entry — 2026-09-02 (Builder):** **`ENC-12` shipped ✅ in [#535](https://github.com/mmackelprang/RTest/pull/535). `ENC-11`'s safety response finally has a voice:** an amber/red fault badge on the Settings nav pill that is correct on every route, and one Radzen notification per browser session on escalation only. A healthy boot stays completely silent. ⚠ **The defect worth not rediscovering: the badge seeded only from change-only SignalR broadcasts, and that made it dead exactly when it mattered.** On a deploy `radio-api` and `radio-web` restart together, so the API's boot config push broadcasts the tier while the web hub is still in its connect-retry loop — the broadcast lands on nobody, the cache stays null, and the badge never appears for the life of the process. Pre-merge review caught it; the fix pulls `GET /api/integrations/encoder/provisioning` (`ENC-8`'s endpoint, no new one) and treats broadcasts as the update channel, not the source. **Verified live: the tier changed before the browser existed and the badge + toast still appeared.** ⚠ **`AudioStateStore` had never been constructed in its life** — zero consumers in `src/Radio.Web`, so its hub cache had never once run. Anything else that plans to "read the cached state" from it needs a consumer first. ⚠ **How to induce the fault tiers on hardware, so nobody re-derives it:** set `RotaryEncoderConfigDefaults` TUNING `max: 99` → `max: 0`; the firmware validates `min >= max` and rejects the **entire** config atomically, so the device keeps its flashed (correct) config and the only mismatch is that one non-safety field → **`Degraded`**, with the knobs still behaving correctly. Then `PUT /api/integrations/encoder/reverse/{i}` → the rejected push also disagrees on a safety field → **`HardFault`**, live, with no redeploy and no lost browser circuit. `sudo sh -c 'echo 3-2.3:1.0 > /sys/bus/usb/drivers/usbhid/unbind'` (and `bind`) gives a genuine mid-session disconnect. ⚠ **A `Degraded` console has its volume clamped exactly as hard as a hard-faulted one** — `VolumeClampFor` returns the tight 2-unit clamp for every tier except `Configured`, while handoff §7.6's table shows it only on the Hard-fault row. The toast copy is spec-verbatim and was **not** changed; the spec defect is logged for Planner in `design/FUTURE-WORK.md`.
>
> **Prior entry — 2026-09-02 (Builder):** **`PHN-1b` shipped ✅ as [#534](https://github.com/mmackelprang/RTest/pull/534). ADR-029 PR 2 is in: `GvMediaClient`, the bounded LRU cache, the API-side `X-RotaryPhone-Auth` handler, and Radio.API's `GvMedia` config block.** Still no endpoint and nothing that plays a sound — PR 3 is the first PR a user can reach. ⚠ **Pre-merge review found 3 HIGH and 5 MEDIUM, and the two worst were in the plan's own literal code.** (1) `File.WriteAllBytesAsync` wrote straight to the final cache path, so a cancelled fetch left a **0-byte file that `TryGetPath` served forever** — and because every hit touches `LastWriteTimeUtc`, the poisoned entry became most-recently-used and was the **last** thing eviction removed. Self-preserving, and PR 3 will pass `HttpContext.RequestAborted`, so a kiosk reload was enough to trigger it. Now staged to `.tmp` + `File.Move(overwrite: true)` under the write lock. (2) The client's `try` covered only `GetAsync`, so **body-phase failures escaped the taxonomy entirely** — a mid-body reset threw raw `IOException`, and `HttpClient.Timeout` elapsing during the body (the *common* case under `ResponseHeadersRead`) threw a bare `TaskCanceledException`; neither carried a `Reason`, bypassing C-18 for the likeliest failure and making the class summary's *"failures throw … carrying a reason"* false. ⚠ **C-14 was half wrong and the box settled it.** The plan says the deploy copies **one** per-machine overlay to both services, so the auth key is *"two keys in one file"*. Measured on `radio`: `api/appsettings.Production.json` is **1057 B, mtime 2026-03-05**, `web/`'s is **75 B, mtime 2026-07-31** — different files, long diverged, and the `test -f` seed guard means neither is re-seeded. So it is **two keys in two files**, setting it is **two** hand edits plus two restarts, and `GvMediaStartupCheck`'s *"both services load the same file"* justification was corrected before merge. What C-14 got right: `src/Radio.API/appsettings.json` **is** replaced wholesale every deploy (rsync excludes only the Production overlay — confirmed live: the deployed file's mtime was that day's deploy, the overlay's six months older), so the non-secret `GvMedia` defaults do reach the appliance. ⚠ **The boot check cannot detect the failure it was written for** — it fires only on an *empty* `AuthKey`; two differing non-empty keys, which is what a mismatch means and the only state producing the 401, warn about nothing. Now stated in the code and pinned by a test rather than left as prose. 🎁 **First container guard in the repo with eager validation** (`ValidateOnBuild` + `ValidateScopes`) — but note honestly that `AddHttpClient<T>` registers the typed client through a **factory**, so `ValidateOnBuild` cannot introspect its constructor; the real constructor exercise is the `GetRequiredService` call beside it. ⚠ **"ADR-029 §17" does not exist** — the ADR's last numbered section is **§15**. The prior entry below cites "§4.2/§17" for the truncation instruction; §4.2 is real, §17 is not, and `MaxSpeechChars` ships as **rejection** deliberately (`PHN-3` owns visible client-side truncation). 📝 **Filed `PHN-5`:** `PhoneContactLookupService` logs raw phone numbers on **four** lines — including `:62` at **Information**, with the contact's real name, into the file sink that persists since `LOG-11` — and the one line it calls masked still logs `contact.Name` in full. ADR-029 §5.1 cites that file as the masking *example*, which is how it propagates. Latent today (its only caller sits behind `PhoneIntegration:Enabled=false`) but one config flip from live. ⚠ **No UAT was run and none was owed** — this PR has no route, no UI and no sound. What *was* verified live: `radio-api` boots with the new registration and `GvMediaStartupCheck` emits its Warning. **Carried to PR 3:** the real gvbridge route's status codes and whether it sends `Content-Length` — the size bound takes a different branch either way, and only the live service settles it. **Still PR 6's:** `PHN-1a`'s three device-only checks.
>
> **Prior entry — 2026-09-02 (Builder):** **`PHN-1a` shipped ✅ as [#528](https://github.com/mmackelprang/RTest/pull/528). The head of the seven-PR phone arc is in, and the ADR claim that scoped it was false.** ADR-029 §8.3 calls D4 *"a lift rather than an invention"* because `FilePlayerAudioSource` *"already implements seeking through `SoundFlowPlaybackService`"*. **Both halves are false**, re-verified against the tree: `SoundFlowPlaybackService` had **no seek method of any kind** across its complete 20-member public surface, and `FilePlayerAudioSource.SeekCoreAsync` assigns `_position = position` — the same field `Position` reads back — under an `IsSeekable => true`. So PR 1 **built** the primitive instead of lifting one; `GetPosition` had **zero callers repo-wide**, confirmed independently, so the fix carried no blast radius. `FilePlayerAudioSource` is **not** fixed — logged to `design/FUTURE-WORK.md` §14a with its own UAT requirement, and it is a candidate row of its own. ⚠ **Pre-merge review found 2 HIGH and 4 MEDIUM, and 7 of the 14 findings were defects in the PLAN, not the implementation.** Both HIGHs were in the plan's own literal code for `AudioFileEventSource`'s completion wait: a `CancellationTokenSource` disposed outside the lock that a waiter was about to read `.Token` from (`ObjectDisposedException` → `Error` state), and `SignalTransportChange()` firing *before* the base class assigns `State`, so the re-armed wait read the pre-transport state — which would have fired `EndOfContent` **while paused**, the exact defect the mechanism was written to prevent. A MEDIUM found the plan's `ValidateMediaId` deny-list defeated by a **scheme-bearing** id (`http:evil.example`): under RFC 3986 a relative reference carrying a scheme resolves as **absolute**, so `new Uri(base, id)` in PR 2 would have escaped the base — an SSRF hole inside the validator written to prevent one. All fixed; an allow-list backstop was added **after** the named checks so every pinned rejection reason is unchanged. **All four `DuckingServiceCharacterizationTests` passed as written, so PR 4's premise is intact** — ducking is still binary and transition-only, and priority still changes no duck level. **Update those tests in PR 4, never delete them.** ⚠ **No browser UAT was run and none was owed** — PR 1 ships no user-visible surface. Three device-only checks (that `Seek` repositions a real MP3, that `Time` advances, that a paused TTS source no longer reports completion) are carried to PR 6; all three degrade benignly. **PRs 2-7 remain unplanned and need a Planner pass each.** Two obligations recorded on them: PR 2 must **mask on every line** (ADR §5.1's cited example masks on one and leaks on two) and must add the first build-and-resolve DI guard in this arc; PR 3 must mint its **own** `playbackId` (`IAudioSource.Id` and `AudioFileEventSource._playbackId` are not equal, while `TTSEventSource` uses `Id` directly) and should settle whether `IEventAudioSource.SeekAsync` widens to `Task<bool>` so a player-refused seek is visible at the seam. Also for Planner: `MaxSpeechChars` ships as a **rejection**, while ADR §4.2/§17 specify **truncation** — the plan governed, but PR 3 should make that call explicitly.
>
> **Prior entry — 2026-09-02 (Builder):** **`ENC-8` shipped ✅ in [#527](https://github.com/mmackelprang/RTest/pull/527).** The encoder Settings surface is live: five cards under System Config → Integrations → Rotary Encoders, the mapping table now served from the router's own dispatch array, and nine false statements corrected in `design/INTEGRATIONS.md`. **`ENC-12` is unblocked and is the next row** — its toast copy ends *"Open encoder settings"*, and that destination now exists. ⚠ **Three defects worth not rediscovering.** **(1) Task 4's hardware gate caught a HIGH regression and is the reason it exists**: unifying the boot and maintenance read-back paths deadlocked the boot push by timeout — the read loop is now the only reader, so awaiting the push before the loop starts means nothing can complete it. It does not hang, it settles in `Degraded`, which tightens the volume clamp to 2 units per event on **every boot**. **(2) The page could never deserialize its own API response** — `Radio.API` serializes enums as strings and the Web DTO enums had no converter, so every card sat on a spinner. **No automated gate can catch this class**: the bUnit rig fails every HTTP call by design, so a null result is the expected state and a green suite is indistinguishable from a dead page. `ApiModels.cs` already documented the identical bug on `ConfidenceBucket`. **(3) Radzen renders only the selected tab's body**, so every markup-absence assertion about a non-default tab passes vacuously unless the test proves the panel rendered first. ⚠ **Two plan claims were false and are corrected in the PR**: `Radio.Web` *can* reference `Radio.Core` statics (the cabinet names are no longer duplicated), and the DTO enums do *not* cross the wire as ints. ⚠ **`Reset counters` copy deviates from the plan deliberately** — it said counters were *"zeroed on the device"*, which the protocol cannot confirm, two lines under a comment saying exactly that.
>
> **Prior entry — 2026-09-02 (Planner):** **`PHN-1a` queued 📋: ADR-029 PR 1, the head of the seven-PR phone arc.** Plan at [`design/plans/PHN-1a-event-playback-seam-contracts.md`](../design/plans/PHN-1a-event-playback-seam-contracts.md), 14 tasks, **no dependencies** — claimable now. ⚠ **Planning falsified one of ADR-029's own load-bearing claims, and it changes the work.** §8.3 calls D4 "a lift rather than an invention" because `FilePlayerAudioSource` "already implements seeking over a local file through `SoundFlowPlaybackService`". **`SoundFlowPlaybackService` has no seek method of any kind**, and `FilePlayerAudioSource.SeekCoreAsync` range-checks its argument and then assigns `_position = position` — the same field `Position` reads back — under an `IsSeekable => true`. A seek on the file player reports success, moves the readout, and changes nothing audible. **That is a fourth instance of the `CLAUDE.md` § Pre-Merge Review comment-accuracy class, and `SoundFlowPlaybackService.GetPosition`'s `// Position tracking not available in current SoundFlow API` is a fifth** — `ISoundPlayer.Time` and `bool Seek(TimeSpan, SeekOrigin)` both exist in the restored SoundFlow 1.4.1. PR 1 therefore **builds** the primitive rather than lifting one; the estimate holds. **`FilePlayerAudioSource` is deliberately not fixed in this PR** — it is a live primary-source path whose persisted resume position hangs off the same field, so it needs its own UAT; it is logged to `design/FUTURE-WORK.md` by the plan's Task 13 and is a candidate row of its own. ⚠ **Read the plan's §5 before claiming PR 4 later:** every ADR claim about the ducking subsystem is independently confirmed (`GetActiveEventsByPriority` and `StopAllDuckingAsync` have zero non-test callers; `GetPriority` is read only inside the dead one; `DuckingStateChanged` fires only on the transition), so PR 4's premise is sound — but it is the first load-bearing use of dead code, and `PHN-1a` ships characterization tests specifically so PR 4's change to it is **visible in PR 4's diff**. Those tests are to be **updated, never deleted**.
>
> **Prior entry — 2026-09-02 (Builder):** **`ENC-4` shipped ✅.** ⚠ **Read this before the next row: the implementation reached `main` WITHOUT a pull request and was therefore never reviewed pre-merge.** Four commits (`507b0d3`, `eb4005e`, `bd762d1`, `29acc01`) were committed directly to `main` and pushed, because a subagent switched the shared working tree off the feature branch mid-cycle and the branch was not re-verified before committing. **It happened a second time in the same cycle**, on the fix branch, which is why this is recorded as a process defect rather than a slip: **any Builder sharing a working tree with subagents must re-check `git branch --show-current` immediately before every commit and every push.** The owed review was run after the fact and found **three HIGH defects, all of them live on `main` and on the appliance** — the volume knob published the mute state from *before* the press toggled it (so every tap asserted the opposite of the truth for 1500 ms, on the one knob with a safety hazard behind it); `EncoderHudService.Dismiss` claimed an ENC-0 disconnect caller it did not have, and a device vanishing mid-hold left the card up **indefinitely** because a hold suspends the dismissal timer; and `StateChanged` was raised unguarded from a thread-pool timer callback, where one throwing subscriber ends the web process and every circuit in it. All three are fixed in #519 with a regression test each. 🔵 **One deviation is left for the owner and is NOT decided:** under `prefers-reduced-motion` the progress ring keeps sweeping rather than becoming handoff §6.5's "filling bar" — defensible, since freezing it hides that a 600 ms hold is arming standby, but undeclared in the plan's §0.3 table. ⛔ **The router index→handler remap was deliberately NOT done** and still belongs to `ENC-5`/`ENC-7`; a test pins the current mapping so the change has to be made on purpose.
>
> **Prior entry — 2026-09-02 (Planner):** **`ENC-8` and `ENC-12` queued 📋 as a sequenced pair**, planned together in one pass because they were about to build the same card twice. **`ENC-8` owns the entire encoder Settings page** — all four cards, the field-level `Sent` vs `Read back` table, and every action button; **`ENC-12` adds no markup to that page**, only the cross-route topbar badge and the once-per-session notification, and it links to `ENC-8`'s page. **Claim `ENC-8` first**: `ENC-12`'s toast copy ends in *“Open encoder settings”*, and shipping the sign before the destination teaches the owner the link is useless. **Five findings Builder must not rediscover.** **(1)** **A reversed knob will become a permanent hard fault with a permanently tightened volume clamp** unless the `reverse` override reaches the *verifier* and not only the wire — `reverse` is a safety field, `Classify` turns a safety mismatch into `HardFault` immediately, and `VolumeClampFor` then drops volume movement from 6 units per event to 2. `ENC-8` §2.3, with a test. **(2)** **`ENC-8` Task 4 is a hardware gate, not a formality** — four later tasks assume a `stream.Write` from a request thread reaches the device while the read loop is parked in an infinite `ReadAsync`. If it fails, **stop and report**; do not switch to a finite `ReadTimeout`, which the shipped code already rejected in writing because HidSharp may surface the expiry as `IOException` and tear the connection down once per timeout forever. **(3)** **The `SystemConfigPage` mapping table is no longer wrong** — quick win #6 ([#489](https://github.com/mmackelprang/RTest/pull/489)) corrected the text, so do not “fix” it; what survives is the second source of truth, and that fix is structural. **(4)** **There is no MudBlazor in this repository** despite `CLAUDE.md` saying so — `Radio.Web` references `Radzen.Blazor` and nothing else; `ENC-8` Task 20 corrects `CLAUDE.md`. **(5)** **`MainLayout` cannot be rendered in bUnit** — its test file is a documented stub, and nothing in `tests/` asserts `.topbar-mute-chip` or `.phone-nav-fault` in markup. `ENC-12` therefore puts every decision in a pure `EncoderFaultRules` class the way `BellHealthRules` already does. **Eleven contradictions between the punch list, the handoff and the shipped code are resolved in the two plans' §0.4 sections; five of them are statements that are false today.**
>
>
> **Prior entry — 2026-09-02 (Planner):** **`ENC-5` and `ENC-7` queued 📋 as one planning pass producing two sequenced PRs.** The punch list is explicit that these are *"one component with two lists … build them together or back to back; building them apart is how they drift"*, so `ENC-5` builds the shared selector component and `ENC-7` consumes it unchanged. Plans: [`ENC-5-source-overlay.md`](../design/plans/ENC-5-source-overlay.md) (18 tasks) and [`ENC-7-presets-knob.md`](../design/plans/ENC-7-presets-knob.md) (11 tasks). **`ENC-4`'s implementation landed on `main` at `29acc01` while these plans were being written**, so `ENC-5` is claimable as soon as that row is marked ✅; `ENC-7` is hard-blocked on `ENC-5`. `ENC-5` edits four `ENC-4` files, so **Builder should re-read them as merged before Task 1** — where the plan and the shipped code differ, the code wins and the PR should say where. ⭐ **The router remap belongs to these two rows and is sequenced so the tree is never in a state where a knob points at a handler that is not there:** `ENC-5` takes indices 1 and 3 and parks the visualiser on index 2 as a seat-warmer (leaving the old source cycler there would give two adjacent knobs two divergent copies of the source selection); `ENC-7` takes index 2. End state `0 = VOLUME · 1 = SOURCE · 2 = PRESETS · 3 = TUNING`, closing the deliberate mismatch recorded in `HANDOFF-NEXT-SESSION.md`. ⚠ **`ENC-4`'s mapping test goes red in `ENC-5`, and `ENC-5`'s goes red in `ENC-7` — both by design.** Each plan says which assertion moves and forbids chasing the red by reverting the remap. **Six findings from planning that Builder must not rediscover.** (1) ⚠ **There are no 7 slots in the preset bank** — the cap is **50**, `RadioPreset` has no `SlotNumber`, the ordinal is re-derived per request, and there is no next-free-slot logic because gaps cannot exist. The design survives intact; `ENC-7` §0.3 has the mapping. (2) **No tuner reports which bands it supports** — `IRadioControl` has no capability member and `GetAvailableBands()` is device-agnostic, so "composition resolves once per tuner" is unimplementable as written; `ENC-5` adds `SupportedBands` with a default interface implementation so the existing test double keeps compiling. (3) **Per-band last-tuned frequency does not exist** — `RadioPreferences` holds one flat `LastFrequency`, and today a band switch clamps the *previous* band's frequency into the new band, landing FM→AM at 1710 kHz every time. It gets **its own configuration section**, because `RadioPreferences` and `RadioOptions` both declare `SectionName = "Radio"` and that section already has two writers with different field sets. (4) **Recall cannot use `POST /api/radio/presets/{id}/load`** — it 400s when radio is not the active source, which is exactly the case the PRESETS knob exists to serve. (5) **`RadioControlPanel` already subscribes to `RadioStateChanged`**, so the "knob and band pills are one state" requirement is met today and the task is a regression guard, not a rebuild. (6) ⚠ **`ENC-9a` did not remove `VisualizerPanel`'s local `_currentMode`** — the punch list cites it as the template for exactly that and it added the missing *subscription* instead; the real template is "one authoritative owner + typed broadcast + a component that re-syncs without echoing". ⭐ **`ENC-7` carries a declared, deliberate deviation forward:** the on-screen bank becomes `PRESETS · n saved`, recorded in Rev 3's header, Designer §4.4 and punch-list §6 so a later consistency pass does not revert it — **Builder puts it in the PR body; Polisher does not flag it.** **One addition to the spec, surfaced rather than silently resolved:** holding PRESETS on a station already saved currently throws a duplicate error the handoff never covers, so `ENC-7` adds `ALREADY SAVED · slot NN`.
> **Prior entry — 2026-09-02 (Planner):** **`ENC-4` queued 📋** with a plan at [`design/plans/ENC-4-encoder-hud.md`](../design/plans/ENC-4-encoder-hud.md). **Both dependencies are met** (`ENC-1` and `ENC-3` shipped 2026-09-01/02), so it is claimable now and is the next row in the punch list's §2 order. **Three things came out of planning that Builder must not rediscover.** (1) **The existing `VolumeChanged` broadcast cannot carry this.** Its only call site is a 500 ms change-detecting poller (`AudioStateUpdateService.CheckVolumeAsync:453-476`) — 2 Hz against a 100 ms requirement — and it says *what the volume now is*, not *which knob moved*, which is the entire trick. The row adds a dedicated push channel with its own ≥50 ms coalescer; that does **not** contradict the "do not add a second throttle" note in `HANDOFF-NEXT-SESSION.md`, which is about `VolumeChanged` and stays true. (2) **The Sleep-variant HUD is observable today, but only on the idle path.** `idle-dimmer.js:73-81` navigates to `/sleep` *without* calling `SetSleepAsync(true)`, so `IsSleeping` is false there and a knob turn acts and renders in place; reached via the Sleep pill it is true, the input is consumed by the wake, and the browser leaves the route — so UAT via the pill would produce a false failure. (3) **The handoff's “reuse `RadioControlPanel.LongPressThresholdMs`” is not literally possible** — it is a private const in a Razor component in `Radio.Web`, while the synthesis has to run in `Radio.API`. The plan promotes the value to `Radio.Core` and repoints the component at it. ⛔ **The row does NOT remap `RotaryEncoderActionRouter`'s index→handler table** — that stays with `ENC-5`/`ENC-7`, and the plan adds a test pinning the current mapping so a later change is deliberate.
>
> **Prior entry — 2026-08-18 (Builder):** **`KIOSK-2` shipped ✅ as [#480](https://github.com/mmackelprang/RTest/pull/480). The kiosk tranche is clear.** Verified on the live box across four `setup-kiosk.sh` runs, reading the installed copies under `/usr/local/bin` rather than the checkout: the healthy path is **silent** (`TIER=silent`, no dialog), a stopped `radio-web` was repaired by one tap with the kiosk up at **4 established connections** and the dialog reading *"The console wasn't running — it's started now."*, a hard failure **held the kiosk back** (dialog up, kiosk `inactive`, **0 processes, 0 connections**) with `Try again` producing a genuine second run and `Open anyway` then launching it, and the shutdown confirm sat untouched for **90 seconds** — GNOME's own powers off at 60 — leaving `uptime -s` unchanged. **The Google Voice bridge stayed at 13 processes with CDP `:9224` answering at every step**, including across `Exit to Desktop`, which took the kiosk 10 → 0. **⚠ Two things this row found that the plan had wrong, both worth carrying forward.** (1) **The accidental-shutdown mitigation was not actually being enforced.** Clearing the persisted DING icon positions works — and DING rewrites them moments later, so the one-shot unset races a writer that always wins. `keep-arranged true` is the setting that makes it stick, and it is now set alongside `arrangeorder 'NAME'` (which was **already** `'NAME'` and had never applied, because `keep-arranged` was `false`). **The live layout before this row genuinely had `Shutdown System` and `Exit Browser` adjacent** with `Radio Console` at the far end — the exact arrangement handoff §2.1 exists to prevent, so this was not a hypothetical risk. The durable framing, since the sort *direction* proved unstable across installs: `Radio Console` is the **middle of three**, and the middle of a three-element sort is the same element whichever way the sort runs — so any future rename must keep it sorting between the other two, not merely preserve `E… < R… < S…`. (2) **`--icon-name` being dropped from zenity 4 cost nothing.** `PROBES.md` framed it as a forced choice between the right glyph and two live buttons; zenity 4 accepts **`--extra-button`** on the stock types, so `--error --ok-label="Try again" --extra-button="Open anyway"` renders the red glyph **and** both buttons in the mockup's own order. **Handoff §6.1 shipped exactly as designed** — no glyph traded, no button dropped, no design decision needed. (`--icon` still parses and is **silently ignored**: the image node is byte-identical with a valid name, a bogus one, and none at all.) **⚠ One of the two "owner's eyes" checks was retired by finding a better instrument, and it generalises well beyond this row: AT-SPI works on this box.** `python3-gi` + `Atspi` expose every dialog's widget tree, **rendered label text, screen extents in pixels, and a working `click` action** — on Wayland, with no screenshot tool. That is how the 56 px buttons became a measurement (**58 px as shipped**; GTK 4's default is 44 px, the plan's `min-height` alone overshoots to 76 px, and `GTK_THEME=Yaru-dark` adds the last 2 px) and how `Try again` / `Open anyway` / `Cancel` were actually pressed. `CLAUDE.md` currently records this box as having **no** remote UI driving at all; that is now too strong. **Only icon legibility at the panel still needs the owner.** **⚠ The 24 px inter-button gap is NOT shipped and could not be** — GTK 4's message-dialog action area keeps a 1 px hairline under three different selectors. Its intent is met by a wider margin than the spec asked for (~444 px buttons, aim point ~222 px from the seam against ~100 px in the spec's model), and it is flagged for the owner rather than quietly worked around. **⚠ `T15` could not be observed live and is not claimed as if it were:** across 17 samples spanning two full refresh cycles the maximum `psidtsAgeSeconds` was **477**, i.e. the bridge is currently refreshing on a **~10-minute** cadence and never entered the 660–1200 trough at all. The trough is verified by **direct threshold testing** instead — 17 synthetic bodies including the exact body captured during a confirmed outage (`psidtsAgeSeconds: 707`, all three liar fields healthy) classifying as `online`/silent. **Do not tighten the `>1200` test to match today's ~500 reset**; a shorter cadence makes `>1200` more conservative, and matching the observation would misreport a dead session the moment the 20-minute cadence returns. **Five pre-merge findings were fixed and two of them made a tool lie:** `--print-status` reported `TIER=silent` while a service was down (`compute_tier` had no `down` arm) while `--dry-run` said `WOULD-START` about the same run; the RotaryPhone-owned ensure script was the one **unbounded** call, so a hang would have wedged the launcher with a `--no-cancel` dialog up and the `flock` held, killing the icon until a reboot (now `timeout 20`); and `· started just now` was being claimed for units that were already running but slower than the 2 s probe. **⚠ Also closed, and it explains a latent trap: `.gitignore`'s `[Bb]in/` was swallowing `deploy/debian-x64/kiosk/bin/`** — `KIOSK-1`'s scripts are in the repo only because they were force-added, and the next helper would have shipped to the box but never to the repo. **Merging alone changes nothing — `setup-kiosk.sh` must be re-run on the box; that has already been done on `radio`.** **Gates:** build 0 errors, `bash -n` clean on all five scripts, and 5 test failures that **reproduce identically on `main`** (4 × `SrcVariableResamplerTests`, a native `libsamplerate` P/Invoke absent on Windows; 1 × a real external NWS API call) — this branch changes no C# at all, which is the `TEST-1` false-signal problem in miniature.
>
> **Prior entry — 2026-08-18 (Builder):** **`KIOSK-1` shipped ✅ as [#479](https://github.com/mmackelprang/RTest/pull/479).** Verified on the live box, not just by gates: `radio-kiosk-exit` left the Google Voice bridge at **13 → 13 procs** with CDP `:9224` still alive; `radio-kiosk-launch` brought up the transient `radio-kiosk.service` with **2 established connections to `:5002`**; and kiosk CDP `:9223` went **`NOT_REACHABLE` → returns version JSON**, which is the claim `CLAUDE.md` now makes. A full `-Runtime linux-x64` deploy printed the new green line `Kiosk is live (14 established connections to :5002, radio-kiosk.service=active)`. **Two HIGH review findings were fixed before merge and both were GV-bridge safety:** the `Exit Browser` icon still ran `pkill -f chrome` (which kills the bridge), and `radio-console.desktop` carried a second, divergent kiosk command line pointing `--password-store=basic` at the **default** profile. **`KIOSK-2` is left 🔒 for Planner to reconcile** — its blocker (the dedicated `--user-data-dir`) is now merged, so it is ready to unblock. **One-time cutover, already applied to `radio`:** a kiosk started the old way on the default profile is deliberately *not* matched by `radio-kiosk-exit` and must be stopped once by hand — never with `pkill -f chrome`. **Prior entry — `KIOSK-1` claimed 🚧 on `fix/kiosk-launch-contract`, and moved above `TEST-1` with the owner's approval.** The promotion is not a re-ranking of the 2026-08-10 tranche: `KIOSK-1` fires on **every deploy** and leaves a dead kiosk screen each time, so it is a tax on every other row's verification — you cannot confirm anything at the panel while the panel is dark. `TEST-1` keeps its place at the head of that tranche. **`KIOSK-2` is left exactly where it was** and stays 🔒 until `KIOSK-1` merges — its scoped exit and single-instance guard both match on the dedicated profile path `KIOSK-1` introduces. **Plan Task A0 is now resolved rather than a gate:** the owner read all four unknowns off the live box on 2026-08-18 (zenity **4.0.1 / GTK 4** → the 56 px CSS belongs in `gtk-4.0/`; `--timeout` / `--default-cancel` / `--width` / `--height` supported but **`--icon-name` is NOT** — zenity 4 dropped it, so per-tier iconography in `KIOSK-2` must come from the built-in `--info` / `--warning` / `--error` glyphs; `systemctl --user show-environment` **does** carry `WAYLAND_DISPLAY=wayland-0`, `XDG_RUNTIME_DIR`, `DBUS_SESSION_BUS_ADDRESS` and `DISPLAY=:0`, which is the inheritance the entire relaunch fix rests on; rotary unit is **`rotary-phone.service`**). Recorded in [`docs/uat/2026-08-18-kiosk-launcher/PROBES.md`](../uat/2026-08-18-kiosk-launcher/PROBES.md) so `KIOSK-2` does not re-derive them.
>
> **Prior entry — 2026-08-18 (Planner):** **two rows out of one approved design handoff, and the split between them is the main judgement in this pass: `KIOSK-1` (the kiosk launch contract) and `KIOSK-2` (the three-icon repair-and-open desktop).** The handoff is [`HANDOFF-kiosk-desktop-launcher.md`](../design-handoffs/HANDOFF-kiosk-desktop-launcher.md), now **`[APPROVED 2026-08-18]`** with all five §11 questions answered in its new §12 — **none of it is to be re-brainstormed.** **⚠ Why two rows and not one, since this arrived as one approved scope.** `KIOSK-1` is an **ops-correctness** row that stands entirely on its own: `Deploy-ToLinux.ps1:376` relaunches the kiosk with `DISPLAY=:0` on a **Wayland** box — a defect its own comment at `:369-374` names and declines to fix — **so every deploy leaves the screen dead**, which the owner hit live today. Its fix is objectively verifiable end-to-end with no UI at all, and it is also the **single riskiest change in the body of work** (a brand-new Chrome profile), which is exactly why it should not be entangled with ~600 lines of new dialog shell. `KIOSK-2` is the **UX** row. Different failure mode, different verification, different fix shape — the same test this file already applies when it keeps `AUD-6`/`AUD-7` apart. **⚠ THE ORDERING BETWEEN THEM IS LOAD-BEARING AND IS NOT A PREFERENCE: claim `KIOSK-1` FIRST.** Every piece of `KIOSK-2` — the scoped exit, the single-instance guard, the launcher — depends on the dedicated `--user-data-dir` existing. Landing `KIOSK-2` first would force matching the kiosk on the **absence** of a flag, which the design explicitly rejects as fragile, and would leave `Exit to Desktop` still able to kill the Google Voice bridge. `KIOSK-2` is therefore **blocked** until `KIOSK-1` merges. **The verified replacement, so nobody re-derives it:** `systemd-run --user --collect google-chrome --kiosk … --ozone-platform=wayland …` inherits the graphical session's environment because the transient unit is started by that session's own service manager. **Confirmed by 2 established connections to `:5002` afterwards — and that count is the meaningful liveness check, not process existence: during the 2026-08-02 outage Chrome was running and `radio-web` returned 200 for ~33 hours while the count was 0.** **⚠ One finding is worth more than either row and should not be read as a side effect: nothing has ever installed the repo's `.desktop` files to `~/Desktop`.** The in-tree `radio-console.desktop` has carried `--password-store=basic` since Aug 11; the live copy still does not. **Three separate instances of that same drift turned up in one day** — the flags, the missing icon, and the 775 mode bit — and they are one root cause, not three bugs. Closing that loop is a first-class goal of `KIOSK-1`. **⚠ A fourth instance of the comment-accuracy pattern, recorded here rather than as its own row.** `Deploy-ToLinux.ps1:146-154` explains, correctly today, why it clears `~/.cache/google-chrome/Default/Cache` and `~/.config/google-chrome/Singleton*`. A `--user-data-dir` profile keeps **both inside itself**, so `KIOSK-1` makes that comment describe paths the script no longer touches **and** silently clears the wrong cache while leaving the kiosk's own lock in place. Written onto the row as a required hunk. **⚠ Recorded so it is not "finished" by a well-meaning Builder: the in-app Blazor favicon (`App.razor:9`) is OUT OF SCOPE.** The owner initially approved it, then **reversed on evidence**: `--kiosk` hides the tab strip, address bar and title bar, so that favicon is **never visible on the appliance** — it would only ever show in a remote tab or a bookmark, which does not justify carrying the dark-surface and 16–32 px legibility risks inside a launcher cleanup. Deferred to its own pass (handoff §12, Q4). **The *desktop* icon is unaffected and fully in scope** — that is the one the owner actually taps and the one that fixes the generic-document-glyph complaint. **⚠ Cross-repo boundary, and it is narrow on purpose:** `gv-bridge-ensure.sh`, its watchdog timer and its nightly restart timer are **RotaryPhone-owned** and a Builder is bringing them under version control in `D:\prj\RotaryPhone` **right now**. `KIOSK-2` **invokes and probes only** — never owns, reimplements, edits, installs or `pkill`s bridge startup — and resolves the script from a candidate list at runtime because its canonical path may move under it. The new-consumer note for the boundary doc's Change Log is a commit in *that* repo, so per the 2026-08-10 precedent it is § Cross-repo handoffs **#8**, not a claimable row. **Also folded in and already decided:** `Exit Browser` → `Exit to Desktop` (Q1); a shutdown confirm that **never auto-proceeds**, replacing GNOME's 60-second countdown that powers the box off on inaction (Q2, overriding the earlier “leave as-is”); the **stateless `psidtsAgeSeconds > 1200`** dead-session test with **no Architect escalation** (Q3 — owner confirmed the field live at `310`); and the four reported components stand at four (Q5). **Placement: appended at the end of the Queue. `TEST-1` stays first — the owner set that — and no existing row moved.** But flagging rather than acting on it, per the standing rule that Planner appends and the owner ranks: **`KIOSK-1` fires on *every* deploy and costs a dead screen each time**, which is a stronger case for promotion than anything else currently below `TEST-1`. Say the word and it moves. **One task in the plan is a gate, not work: Task A0 probes the box and pins four unknowns** — zenity's GTK major version (which decides whether the 56 px CSS goes in `gtk-3.0/` or `gtk-4.0/`), `--timeout` / `--icon-name` / `--default-cancel` support, whether `WAYLAND_DISPLAY` is present in `systemctl --user show-environment` (which the whole relaunch fix rests on), and the `rotary-phone` unit name. **Several later choices branch on its output; it must run first and its answers get committed as `docs/uat/2026-08-18-kiosk-launcher/PROBES.md`.** _Nothing in the entry below is superseded — this pass adds rows and notes only._
>
> **Prior entry — 2026-08-11 (Planner):** **one defect from today's production deploy, queued as TWO rows rather than one: `AUD-6` (output device identity is an enumeration ordinal) and `AUD-7` (the reported active output diverges from where audio physically goes). The diagnosis is complete and neither row is to be re-brainstormed.** **The measurement, taken on the box across today's deploy restart:** on **Aug 10 16:17** MiniAudio enumerated `[0] AB13X USB Audio Analog Stereo` / `[1] Built-in Audio Analog Stereo (IsDefault=True)`; on **Aug 11 15:04** it enumerated `[0] Built-in Audio Analog Stereo (IsDefault=True)` / `[1] AB13X USB Audio Analog Stereo`. The persisted value in the config store is the string **`playback-1`** on both days. **On Aug 10 that meant the Soundbar; on Aug 11 it means USB Audio Out. Nothing in the store changed — the meaning did.** **Why two rows and not one, since this arrived as one report — the split is deliberate and is the main judgement in this pass.** `AUD-6` is a **persisted-format defect**: `SoundFlowDeviceManager.cs:517` mints `Id = $"playback-{i}"` straight off the enumeration index and that string is what reaches storage, while resolution back to hardware is **pure string parsing, not a lookup** (`SoundFlowAudioEngine.GetDeviceIndexById:1030-1043` is an `int.TryParse` and nothing else). Its fix is a stable key **plus a migration**, because every existing store holds ordinals. `AUD-7` is a **missing-call defect** with an entirely separate mechanism, and investigating it sharpened the owner's diagnosis in a way that matters: it is **not** that the two concepts "are tracked separately and not reconciled at startup" — it is that **the native device switch is reachable only from the interactive HTTP path.** `SoundFlowAudioEngine.SwitchPlaybackDevice:838` — the only code anywhere that stops, disposes and re-initializes `_playbackDevice` — has **exactly one caller**, `DevicesController.SetOutputDevice:250-254`. The startup path never calls it, and `SoundFlowDeviceManager.SetOutputDeviceAsync:213-244`, which the gate's own comment nominates as the thing that performs the swap, **does not touch the native device at all** — it validates the id against a cache, assigns a string field, and persists. **Consequence, and it is the reason `AUD-7` is not merely the second half of `AUD-6`: `AUD-7` is DETERMINISTIC, not intermittent.** It fires on **every** restart where the persisted preference is not the system default, with or without any reordering. Only `AUD-6` needs the enumeration to shuffle. Different mechanism, different trigger, different fix shape, different verification — which is the same test this file already applies when it keeps `GV-6`/`GV-8` apart. **⚠ THE ORDERING BETWEEN THEM IS LOAD-BEARING AND IS NOT A PREFERENCE: claim `AUD-6` FIRST.** `AUD-7`'s fix makes startup **act** on the persisted preference. Acting on an unstable key is strictly worse than ignoring it — shipping `AUD-7` alone against today's store would convert a **mis-report** into a **mis-route**, sending audio to USB because `playback-1` now resolves there. Full reasoning on the rows and in § Dependency / ordering notes. **⚠ RECORDED SO IT IS NOT REOPENED: this exact fragility was raised as a hypothesis during the 2026-08-10 debugging session and was CORRECTLY FALSIFIED as the cause of the soundbar silence.** The app had opened the right device; the real cause was the Cast startup mute, shipped in **#468**. **That falsification stands and must not be relitigated.** What is new is that the *fragility itself* has now been observed firing — a different claim from the one that was tested and rejected. **Thematically these are the siblings of `AUD-2` and `AUD-4`,** which turn on **source** key identity (`sdr-radio-<guid>` vs `Radio-<guid>`); this pair is **device** key identity. **Four rows now turn on an identifier that is not stable being used as if it were** — cross-referenced in both directions. **⚠ A FIFTH INSTANCE OF THE COMMENT-ACCURACY PATTERN, found while verifying these rows and recorded in § Dependency / ordering notes rather than as its own row.** `CLAUDE.md` § Pre-Merge Review currently enumerates three worked examples of a comment asserting something the code does not do; `AUD-7` supplies a fourth (`SoundFlowAudioEngine.cs:222-224` assigns a responsibility to a method that does not discharge it) and its pinning test supplies a fifth (`StartAsync_PersistedLocalDevice_RoutesThroughGate:81-83` says *"not just the device-manager swap"*, naming a swap that does not exist). **Placement: `AUD-6` then `AUD-7`, immediately after `AUD-1` and above `AUD-5`. `TEST-1` is untouched at the top — the owner set that — and no existing row moved.** Rationale on the ordering note below. **⚠ Evidence-handling note, because the owner is about to invalidate half of it on purpose: the live `/api/devices/output` capture on these rows is a snapshot as of `0b2ebcb`, not permanent state.** The owner is about to run hands-on UAT and will re-select "Soundbar" by hand, which writes `playback-0` and makes the UI truthful again. **Do not read a later truthful `/api/devices/output` as evidence that `AUD-7` is fixed** — re-check after a restart, which is the only condition under which it fires. **All citations in both rows were re-verified against `main` @ `0b2ebcb`** after PRs #463 and #464 merged; neither touched any file either row cites. _Nothing in the entry below is superseded — this pass adds rows and notes only._
>
> **Prior entry — 2026-08-11 (Planner):** **one new row: `AUD-5`, a genuine pre-existing defect surfaced by PR #473's review — plus a staleness pass, because #471, #472 and #473 have all merged since the entry below was written.** **`AUD-5`: a Cast connection that is no longer current can persist its volume as the system master volume.** `GoogleCastOutput.SyncInitialVolumeAsync` is a *read* of device status, yet its success path fires `CastVolumeChanged`, whose **sole subscriber** (`AudioStateUpdateService.OnCastVolumeChanged`) unconditionally sets **and persists** `AudioManager.MasterVolume` — and **nothing re-checks `_connectionGeneration` between the status response and the event fire.** `IsInitialSync` exists on the event and is **never branched on**; its only two uses in the codebase are log-message interpolation, so an initial status read is treated identically to the user turning the knob on the Chromecast. **Two things the fix must respect, both settled during the assessment and both written onto the row so they are not re-litigated: (1) widening `_lifecycleLock` will NOT close this** — the exposure is the *event fire*, not the field read, and widening it would hold a lock across a SharpCaster network call, i.e. re-create the multi-second output-picker hang `AUD-3` was designed to avoid; the correct shape is a **generation re-check immediately before the fire**, plus a deliberate decision on whether to branch on `IsInitialSync` at all. **(2) It PREDATES #468** — all three links landed together in `b420edc` (2026-02-11), six months earlier, verified via `git log -S "IsInitialSync"` and `git merge-base --is-ancestor`; **do not "fix" it by unpicking the Cast synchronization work.** **Also recorded on the row: what is NOT wrong.** The three unsynchronized sibling reads (`SyncInitialVolumeAsync` / `SetCastVolumeAsync` / `SetCastMuteAsync`) were assessed and found **safe** — `_client` is never nulled after assignment, each dereference sits in a `try`/`catch`, and the client-identity race self-neutralizes because `ConnectAsync` disconnects any old client; **PR #473 wrote that reasoning into `GoogleCastOutput.cs:32-104`.** The bug is *downstream* of those reads. **Placement: `AUD-5` sits immediately after `AUD-1` in the correctness band — `TEST-1` is untouched at the top, and no existing row moved.** Rationale on the ordering note below. **⚠ Three corrections to the entry beneath this one, all now stale: (a) PR #471 has MERGED (`61187bb`)** — it is no longer 🚧 in flight, and its predicted anchor churn **did not materialize**: every anchor in `AUD-1`, `AUD-2` and `AUD-4` re-verifies **byte-exact** on `0870410` (`FilePlayerAudioSource.cs:1988`/`:2112` survived #471's edits to that very file, and #471 touched **none** of the files `AUD-2` or `AUD-4` cite). **(b) PR #473 (`0870410`) shifted every anchor below `:32` in `GoogleCastOutput.cs` by exactly +66** — so `AUD-3`'s ~30 historical citations in that file are pre-#473 and must be re-sited before reuse; `AUD-5`'s are post-#473 and verified. **(c) `AUD-3`'s closing observation that the class comment "asserts an invariant the code does not hold" is now FIXED** — that is precisely what #473 corrected, and the corrected comment goes on to document `AUD-5`'s exposure at `:95-104`. **⚠ Also recorded, and it may matter more than it looks: `docs/BUILDER_PROMPT.md` has NEVER existed, and the "Handoff Protocol at the top of `docs/BUILDER_QUEUE.md`" that the Builder role definition points at is not there either — so every Builder dispatched at this project is being pointed at two documents that do not exist.** Deliberately **not** made a queue row; see § Dependency / ordering notes for the decision and its reasoning. **And for the record: PR #473's pre-merge checklist item landed in `CLAUDE.md` under a new `## Pre-Merge Review` section**, chosen because this repo has no `CONTRIBUTING.md` and no PR template, and per-plan checklists die with their plans. _Superseded by this entry: the "🚧 PR #471 is IN FLIGHT" framing throughout, and the expiry warning on the `8b1ce0a` anchor re-verification (it did not expire — it was re-checked and holds)._
>
> **Prior entry — 2026-08-11 (Planner):** **status-accuracy pass on the 2026-08-10 tranche. Not new scoping: `AUD-3` is SHIPPED, one ordering note said the exact opposite of the truth, two `AUD-1` anchors moved, and `AUD-4` gained a third layer nobody named.** The 2026-08-10 entry below was written while **PR #468 was open**. It has since been **extended and merged as `8b1ce0a`** — so that day produced **four merged PRs, not three** (#467 ✅, #468 ✅ `8b1ce0a`, #469 ✅ `c129e0d`, #470 ✅ `dea1e02` — the queue rows themselves), with **#471 🚧 still in flight** (`fix/serialize-native-device-enumeration`, native `pa_mainloop` enumeration + device-lifecycle gating; **5 commits ahead of `main`, 7 behind — verified unmerged, so no row is invented for it**; see § Dependency / ordering notes). **`AUD-3` is ✅ SHIPPED — read the code before repeating the old summary.** The owner directed the race be closed **before** #468 merged, and it was, in commits `47da897` + `1fded0c`. **Verified against the merged diff, not the merge report:** all three `_client` / `_connectedReceiver` reassignment sites the row cited are now inside a new `GoogleCastOutput._lifecycleLock` (`:39`); the NRE mechanism the row named is *structurally* gone because `ConnectAsync` resolves the receiver into a **local** and never touches the field until `TryPublishConnectionAsync` (`:599`) validates a connection generation; and the engine grew exactly the API change the row predicted — `BeginCastConnectAsync` (`:361`) / `TryCommitCastConnectAsync` (`:387`) over a `_castConnectEpoch` (`:65`) bumped inside `SetActiveOutputAsync`'s `_activeOutputLock`, so the commit re-checks **and** tears down under one acquisition. All six critical sections are await-free auto-property/field swaps that never re-enter the engine, so the stated lock order (`_fallbackLock → _activeOutputLock → _lifecycleLock`) has no cycle. **⚠ But three things the row asked for did NOT ship, and they are recorded on the row rather than quietly dropped:** (1) **the hardware UAT the row explicitly demanded never happened** — #468 added **zero** files under `docs/`, and verification is desk-only (a loopback socket + a substituted transport); this is the **GV-8 `M-1` situation again** and must not be recorded as proven; (2) **the service-level commit call is untested** — `AudioEngineInitializationServiceStartupTests` builds the service with `new Mock<IAudioEngine>()` (`:381`) while both epoch call sites gate on `_audioEngine is SoundFlowAudioEngine` (`:522`, `:569`), so `castEpoch` is `null` in **every** one of those tests and the commit branch is dead code there (the engine method itself has 4 direct tests — it is the *wiring* that is unpinned); (3) closing the test gap cost **two** new `internal` seams (`ConnectRaceHookForTests` `:54`, `ConnectTransportOverrideForTests` `:64`) — real design debt, and the **second** time this codebase has bought coverage with a seam, which is why it is now folded into `TEST-2` as a pattern rather than an incident. **⚠ `AUD-4` gained a genuinely new problem that no one anticipated, and it changes what that row has to do.** #468 also rewrote `AudioSourceBase.StopAsync` (`:100-124`) to stop gating teardown on `State`, and its new doc comment asserts that **`StopCoreAsync` is "the only code that detaches the component."** `AUD-4`'s row asserts the real detach is `SoundFlowPlaybackService.StopAsync` → `MasterMixer.RemoveComponent`. **Both cannot be the whole truth, and `AUD-4` names two layers where there are three.** Whoever claims it must reconcile that before unifying anything — unifying two layers while a third has just moved underneath them is how `03a6fea` went wrong in the first place. **⚠ Line-number citations re-verified against `main` @ `8b1ce0a`** (post-#468), exactly as the tranche was re-verified against `c129e0d` last time. **Two anchors were stale and are corrected: `FilePlayerAudioSource.cs:1968 → :1988` and `:2092 → :2112` (#468 moved that file +20 lines).** Everything else in the tranche re-verified **byte-exact and unchanged**, including the ones most at risk: `appsettings.json:91`, `AudioSourceBase.cs:28` (#468 touched the file but its hunk starts at `:97`), all nine `SoundFlowPlaybackService` anchors, all seven `AudioManager` anchors, all of `TEST-2`'s `BluetoothAudioSource` dispatch sites, `TEST-1`'s two, `OPS-2`'s seven `PackageReference` lines, and `OPS-3`'s `radio-web.service:4`/`:12-22`. **`TEST-1` stays first — the owner's ranking is untouched; only `AUD-3`'s status moved.** _Superseded by this entry: the 2026-08-10 banner's "#468 🔵 open" framing, its `AUD-3` paragraph, and § Dependency / ordering notes' "Do not read PR #468's merge as closing `AUD-3`" — which, after the extension, says the opposite of what the merged code does._
>
> **Prior entry — 2026-08-10 (Planner):** **eight rows queued out of one "no audio from the soundbar" report, which decomposed into five distinct bugs across three PRs. This is the deferred remainder — the scoping is already done and none of it needs re-brainstorming.** Three PRs came out of that day: **#467 ✅** (systemd restart limiter made functional + crash-forensics groundwork), **#469 ✅** (cross-source metadata contamination + BT state clobber), **#468** — recorded that day as *"🔵 open, awaiting an owner decision"*, **since extended and MERGED as `8b1ce0a`; see the 2026-08-11 entry above** — (Cast confirm-before-unmute + state-independent source teardown). **What is queued here is what those three deliberately did *not* fix.** **Ranked highest: `TEST-1` — the suite is producing false CI signals, and that already cost this session a wrong diagnosis.** Four tests failed under timing/load pressure and passed on retry. The bUnit one (`VisualizerPanelTests.cs:184-193`) races a real `await` and wants `WaitForAssertion` — **five files in that project already use the idiom** — but the three `Radio.API.Tests` timeouts are a **different** failure mode (30–46 s under full-suite load, 22/22 in ~5 s in isolation), and **underneath both sits the actual defect: unit tests can reach an ambient `localhost:5000`.** A unit test whose result depends on whether `radio-api` happens to be running on the self-hosted runner is the root problem. It is ranked first because a false CI signal **contaminates the verification of every other row**. **⚠ `AUD-1` carries a danger note that must not be skimmed: do NOT "fix" `UseShazamForAllSources` by setting it `false`.** The flag conflates two independent decisions — *always fingerprint BT* (**necessary**: this session proved AVRCP cannot supply album art on this box — BlueZ 5.72 ships **no BIP/cover-art implementation**, and 7 days of data show **0 AVRCP-sourced art vs 2,560 SongRec-sourced**) and *let SongRec overwrite AVRCP title/artist/album* (**not** necessary; it rewrites `Enter Sandman (Remastered)` → `Enter Sandman`). Setting it `false` makes the gate at `BluetoothAudioSource.cs:837` false and `BackgroundIdentificationService.cs:260` hard-return — **BT loses album art entirely.** The wanted behaviour already exists at `BluetoothAudioSource.cs:893-905`, on the branch the flag never takes. **`AUD-2` is investigation-first and may legitimately close as "no defect"** — an **unverified code-read inference** that SDR mints `sdr-radio-<guid>` (`SDRRadioAudioSource.cs:908`) while `AudioManager` addresses the same source as `Radio-<guid>` (`AudioSourceBase.cs:28`). If it holds, **TTS and event audio never duck the radio**, silently — none of the gain/duck setters check membership, and `SetGainOffset` still logs `"Applied gain offset …"` on a key that matched nothing. Ducking is a documented core pattern in `CLAUDE.md`, so if confirmed this is significant. **`AUD-4` is the same key mismatch seen from the teardown side** and carries the matching trap: **sweep `_activeComponents`, not `oldSource.Id`.** It also renames `SoundFlowMasterMixer` — a `List<IAudioSource>`, **not** the audio mixer — whose log line *"Removed audio source … from mixer"* is precisely why commit `03a6fea` was applied **one layer too high and silently did nothing for months**. **`OPS-3` (`BindsTo=`) is the one row here that must NOT auto-merge on green** — it changes production service coupling; its reasoning is already written into `deploy/common/radio-web.service:12-22` by #467 and needs no re-deriving. **`OPS-2` is hygiene, not a bug fix** — a floating-version theory was investigated today and **DISPROVED** as the cause of a CI failure; pin to what currently resolves, **upgrade nothing**. **`AUD-3` is 🔒 on PR #468 rather than on a row** — a deviation from the status legend, recorded rather than forced: #468's post-`StartAsync` teardown guard closes the **observable outcome** of the Cast connect/teardown race, **not the race**, and the proper fix changes the engine's output API and wants hardware UAT. _**⚠ SUPERSEDED 2026-08-11** — true of #468 **as it stood on 2026-08-10**. The owner then directed the race be closed before merge, and it was (`47da897` + `1fded0c`): the merged `8b1ce0a` closes the race itself, and **`AUD-3` is now ✅ shipped**. The "wants hardware UAT" half of this sentence is the part that survives — that UAT still has not happened. See the 2026-08-11 entry and the `AUD-3` row._ **`TEST-2` records a coverage limit so it is not mistaken for coverage** — #469's deferred-capture test reaches the acquisition through the **internal seam**, never the `capture is …` branch dispatch, because constructing either type needs a native SoundFlow `AudioEngine`; it may legitimately close as "still infeasible." **One approved item deliberately did NOT become a queue row: the uncommitted cross-repo boundary-doc edit** → § Cross-repo handoffs **#7**, because the fix is a commit in `D:\prj\RotaryPhone`, not work claimable here. **Worth knowing: the 2026-07-16 entry that established the "commit it there separately" precedent is ITSELF still uncommitted** — so this is a recurring miss of the protocol that entry documents, not a one-off. **⚠ Every line-number citation in these eight rows was re-verified against `main` @ `c129e0d`** (post-#467/#469) rather than copied from the session notes: #469 moved `BluetoothAudioSource.cs` by ~28 lines, so **the session's own numbers are pre-merge and must not be trusted** for that file.
>
> **Prior entry — 2026-07-31 (Planner):** **GV-5's plan reconciled against post-GV-8 `main`. Refresh pass, not a re-plan — and it surfaced one real gap plus one decision the owner should bless before Builder claims the row.** GV-5's plan was written 2026-07-30, before PR #461 merged; every ADR-028 decision **still holds and was re-sited, not revisited**. **(1) Line numbers moved in the three files GV-8 touched** and every anchor in Chunks 5/6/6b was re-verified against `main` — `PhonePage.razor` **+109** (all above `:686`), `PhoneTextsPanel.razor` **+51** (`+47` before `@code`), `PhoneMessagesPanel.razor` **+12**. Re-verified byte-exact and *unchanged*: `ApiModels.cs:1187-1188`, `PhoneHubService.cs:25`/`:94`, `MessageBubble.razor:38`, and **`GvBridgeSendService.cs` in full** — GV-8 never touched it, so Chunk 2's whole-file replacement stands as written. **(2) `GvResult<T>` is now adopted for the send path, and it needed a small extension first — new Chunk 0.** GV-8 built `GvResult` to be reused, but it models *"success carries a value, failure carries none,"* which is right for a read and wrong for send: **`HttpError` sets `Value = null`, and that is a documented, test-pinned invariant** (`GvResult.cs:58`; `GvResultTests` asserts `Assert.Null(result.Value)`). GV-5's mapping is driven off the **`Code` in the body** (nine codes, ADR-028 §2) and needs **two** fields off a non-2xx — `Code` and `Error` — where `GvResult` carries one. Chunk 0 adds a **separate `FailureBody` + `HttpErrorWithBody`**, deliberately leaving `Value` null so GV-8's invariant and **GV-6's branch idiom survive untouched**; widening `Value` was considered and **rejected on the record**. ~50 lines src + ~25 test, additive only, no existing factory/property/test changes. **⚠ (3) A trap for anyone adopting the idiom the obvious way, recorded loudly because it fails SILENTLY.** `GvBridgeApiService.ReadErrorCodeAsync:312` tries `{ "error", "Error", "code", "Code" }` **in that order, first match wins**. Correct for the read routes (`{"error":"upstream_error"}`) **and for GV-6** (`{"error":"markread_disabled"}`) — **wrong for `/sms/send`**, whose body carries **both with opposite meanings**: `code` is the machine taxonomy, `error` is human prose. Routing send through that helper returns the **prose**, all nine codes fall through `MapCode`'s `_ =>` arm, and the taxonomy collapses to one generic failure — the exact class of quiet bug GV-5 exists to remove. GV-5 therefore deserializes the whole typed `SendSmsResponse` on non-2xx and does **not** reuse the helper; a warning comment is added at the helper rather than reordering it (two shipped call sites depend on the current order). **🔵 (4) ONE OPEN DECISION — the composer during a failed load (GV-8 UAT `O-2`). Recommendation written, owner to bless.** `@ComposeBar()` (`PhoneTextsPanel.razor:101`) renders **unconditionally**, below whichever of GV-8's four branches won — so a pane that just said *"Couldn't load messages."* still offers a Message field and Send. GV-7 is forbidden from re-deciding composer behaviour, so **this is GV-5's to answer**. **Recommendation: disable with a stated reason** (`"Reply once this loads."`), **not hide, not leave live** — and it is **not a taste call**: `PhonePage.OnOptimisticAppend:856` does `_openThreadMessages ??= new()`, so **one send flips `Messages` non-null, GV-8's `Error && Messages == null` guard goes false, the pane falls through to the LIST branch, and the error state silently vanishes — replaced by a single outbound bubble that reads as the whole conversation.** Precedence for all four composer reasons is now specified once (most-permanent-first: un-repliable → failed load → degraded/dark → normal), extending the rule the Test Plan already had at §D2/31. **(5) `BumpThread`'s fix got a companion guard.** GV-8 added three sites keyed on `_openThreadId`; Chunk 5 Step 4 lets a row's `ThreadId` change under an open conversation, and all three would then no-op **silently**. **(6) Three pre-existing plan defects fixed** (none GV-8's doing): a test snippet referencing a `NeverCompletesHandler` class that **does not exist** (real helper is `BlockingHandler`), the plan's only prose-only step made literal, and a Test-Plan numbering collision. **(7) Duplicate-thread-row bug: STILL REPRODUCES** — `BumpThread` (`PhonePage.razor:828-849`) is **absent from GV-8's diff**, still matches on `ThreadId` alone with an unconditional insert-new `else`. Still **derived from source, not observed live** (needs `SendEnabled=true` on both sides). **Net: 8 chunks → 9, 8 tasks → 9.** Test Plan gained the live-verification preconditions this project keeps re-deriving (`192.168.86.50`, `-Runtime linux-x64`, the `psidtsAgeSeconds` blackout clock, and the binary-freshness grep) plus the note that **`auth_unavailable` is the one code observable for free** during a natural blackout.
>
> **Prior entry — 2026-07-31 (Planner):** **GV-8's follow-ups triaged: 4 candidates in, 1 new row out.** The Polisher and Tester passes on PR #461 surfaced four things that were correctly *not* fixed inside it. Triaged rather than queued wholesale, because three of the four are not GV-8-shaped: net result is **one new row (UX-1), two fold-ins, one deliberate non-row**, plus one outstanding verification recorded so it is not silently assumed proven. **GV-8 itself is not re-litigated** — it is merged, its UAT passed 10/10 with 0 HIGH / 0 MEDIUM under a genuine upstream 502. **(1) UX-1 📋 — skeleton shimmer amplitude (UAT `L-1`), design-led, app-wide.** **The shimmer is not broken and this row must not be re-filed as if it were:** `Animation.currentTime` advances 0 → 117 ms and **14.5 % of pixels change** between frames 116 ms apart against a **0 %** static control. What is marginal is the *amplitude* — `--surface-raised #141416` → `--surface-overlay #1A1A1D` is **6/255** stop-to-stop, measured peak frame-to-frame change **3/255**. `.skeleton-loading` is the primitive behind **every** skeleton in the app (27 `<Skeleton>` call sites across 6 pages plus 38 raw nodes in the phone panels), so this is a **design-token decision needing a Designer answer first**, not a GV-8 bug. **(2) `L-2` folded into OPS-1, not stood up alone.** `Deploy-ToLinux.ps1:51` defaults to `-Runtime linux-arm64` while the box is **`x86_64`** — the literal documented invocation ships ARM binaries to an x64 host, which nearly invalidated the GV-8 UAT. Folded because it is the **same file and the same failure class as OPS-1's existing scope** — *the deploy reports success without proving what it did* — and a separate row would put two PRs on one script for a ~5-line change. Recorded as splittable back out if OPS-1 slips. **(3) The thread-list `== null` guard folded into GV-9, not stood up alone.** `PhoneTextsPanel.razor:162` still has a bare `else if (Error)` where the canonical form is `Error && <collection> == null` (`PhoneMessagesPanel.razor:110`/`:78`), which is exactly what GV-8's M-1 fix shipped one branch over at `:61`. Builder deliberately left it — it is **dead code in production** (the panel's only call site mounts it in conversation mode only) and was not in Polisher's findings. **Folding it in anyway, because the file itself argues for it:** its own comment keeps the dead skeleton markup *"in sync so it isn't the next thing someone copies,"* and the same reasoning covers the guard. **Two consequences recorded on the row: GV-9 is no longer CSS-only**, and Builder's deferral note is **corrected** — no existing test sets `Error` in thread-list mode, so the behaviour is unasserted in *both* directions and the fix must **add** an assertion rather than preserve one. **(4) Playwright MCP being unusable in WSL is deliberately NOT a queue row.** It is environment/tooling, not product: the fix is either installing Chrome (needs root) or repointing the plugin at `--browser chromium` (the user's own config, which the Tester correctly declined to modify). Neither is a PR against this repo. The Tester's working substitute is recorded in full in **§ Dependency / ordering notes** so the next UAT does not re-derive it. **(5) M-1 is live-UNVERIFIED and must not be counted as proven** — see the GV-8 row and § Dependency / ordering notes. **(6) `O-1` and `O-2` were checked and are genuinely already tracked** — `O-1` (the reconnect banner cannot fire during a blackout) is § Cross-repo handoffs #6, `O-2` (composer mounted behind the error state) is GV-7's `F-3`. One tightening applied to GV-7: its composer decision was written before an error state existed on that pane, so the row now names it.
>
> **Prior entry — 2026-07-31 (Builder):** **GV-8 ✅ SHIPPED as PR #461. The texts pane can finally say "this failed to load."** UAT F-1 (HIGH) and the *state* half of F-2 are closed: `GvBridgeApiService.GetSmsThreadMessagesAsync` now returns a **`GvResult<T>`** outcome instead of a bare `null`, `PhonePage` stops coalescing failure into `?? new()`, `PhoneMessagesPanel` finally forwards the `Loading`/`Error`/`OnRetry` parameters that had existed unused on `PhoneTextsPanel` since GV-3, and the pane branches **skeleton → error → empty → list** so "Start the conversation below." is reachable only for a genuine zero-message result. **[Live UAT](../uat/2026-07-31-gv8-error-state/REPORT.md): 10/10, 0 HIGH, 0 MEDIUM**, confirmed under a **real upstream 502** during a natural blackout rather than a synthesised failure — and C7 confirmed the *opposite* lie was not introduced: a genuinely empty group thread still renders **empty**. **One user-visible delta by design (Task 6): a failed open no longer marks the thread read**, and a *successful Retry* now performs the read-marking the failed open skipped. **Three durable operational facts were recorded out of this cycle, because two sessions had to rediscover the first two:** (1) **the box is `192.168.86.50`** — `radio`/`piradio` do not resolve from WSL (→ `CLAUDE.md` § Deployment); (2) **`psidtsAgeSeconds` from `:5004/api/gvbridge/status` is a live blackout clock** (`<660` healthy / `660–1200` blackout) **and the only honest field in that payload** — `available`/`degraded`/`cookiesValid` all read healthy through a confirmed outage (→ `design/INTEGRATIONS.md`, and § Dependency / ordering notes below, replacing the journald probe); (3) **`grep -ac <branch-only-symbol> /opt/radio-console/web/Radio.Web`** is the interim web-freshness gate until OPS-1 ships a real version endpoint (→ the OPS-1 row + `CLAUDE.md`). **Next up: GV-6** (adopts `GvResult<T>`), then **GV-7** (whose header/empty design now sits on a pane that *can* express failure). **Prior entry — 2026-07-31 (Planner):** **GV-8 now has a plan** ([`plans/.../gv-texts-load-error-state.md`](../superpowers/plans/2026-07-31-gv-texts-load-error-state.md), 7 tasks, branch `fix/gv-texts-load-error-state`). Status stays **📋** — Builder claims it. The plan follows the row's scope verbatim and adds nothing to it silently: three additions beyond the literal row (clearing the previous thread's messages on open — *required*, or the skeleton branch stays unreachable; a stale-response guard; and **Task 6**, which skips the durable mark-read and restores the unread marker when the bodies failed to load) are listed in the plan's § "Scope additions beyond the literal queue row," each marked droppable, with **Task 6 droppable in full**. Merging with GV-6 was reconsidered while planning and **rejected on the record** — the shared shape is ~60 lines and GV-6's remainder is behaviour (a once-only Warning plus a call-suppressing latch), not plumbing; `GvResult<T>` is introduced in the reusable form GV-6 adopts later. **Prior entry — 2026-07-31 (Planner):** **UAT + root-cause pass on live GV data: F-1 turned out to be THREE defects across two repos. GV-8/GV-9/GV-10 queued; GV-7's "design blind" warning retired.** First: **the upstream parser fix (`627b928`) landed and real GV data IS now flowing on both surfaces** — 20 SMS threads, 20 voicemails with real transcripts — which **supersedes the "read data blocked upstream" status recorded below** and is what made this UAT possible at all. What the pass then found: opening a text thread frequently renders **"Start the conversation below."** with no error, no spinner and no retry ([UAT F-1](../uat/2026-07-31-gv-live-data/REPORT.md), HIGH). A [root-cause pass](../uat/2026-07-31-gv-live-data/F-1-DIAGNOSIS.md) decomposed that one symptom into three independent defects. **The UAT's own guessed explanation — Google Voice throttling — is FALSIFIED**, three ways: the upstream status is `401 Unauthorized` and **never 429**; failure tracks **wall-clock in a clean 20-minute square wave**, not request volume (our constant-rate 60s poller shows the identical on/off pattern); and recovery lands on fixed boundaries rather than after a variable cooldown. **(1) Defect A — theirs.** GV PSIDTS goes stale ~11 min after each refresh but their CDP refresh fires only every ~20 min with **no reactive refresh on 401** → a deterministic **~9-minute auth blackout every 20 minutes** → HTTP 502 to us; **11 of 11** of our 502s fall inside a dead window. Their `/api/gvbridge/status` also reports `available:true, degraded:false` **during** a blackout, so our "Google Voice is reconnecting" banner never fires in the exact window it exists for. **(2) Defect B — theirs.** Thread ids containing `/` arrive as literal `%2F` (Kestrel deliberately does not decode `%2F` in paths) and fail an exact string compare → **HTTP 200 with `messages: []`**. **Reproduced deterministically in a healthy window.** Framing correction worth carrying: the predicate is **"the thread id contains `/`"**, *not* "the thread is MMS" — `g.Group Message.<base64url>` ids can contain `/`, and group threads simply happen to be the MMS threads. **Not fixable client-side**; both escaping workarounds were tested and both fail. **(3) Defect C — ours → GV-8 📋.** `GvBridgeApiService.GetSmsThreadMessagesAsync` collapses every non-2xx/timeout/deserialization error to `null`, then `PhonePage.razor:632` does `?? new()`, making a 502 **byte-identical** to a genuinely empty conversation. **GV-8 ships independently of A and B and is deliberately NOT blocked on them — ours makes the failure honest, theirs makes it rare; neither subsumes the other.** **(4) GV-7 is updated, not blocked.** Its "⚠ LIVE OBSERVATIONS INCOMING" warning is retired because the observations now exist; the row points at them, most importantly **G-1 — the "2" in `Texts 2` is an UNREAD COUNT, not a thread count (there are 20 threads)** — and **G-3 — zero opaque 36-char sender IDs are reachable from this surface** (no pagination), so that case is **untested against real data, not proven absent**. **G-4 de-risked the layout concern the row was written around:** a 36-char ID measured **safe at 1920×720**, no truncation needed. **(5) GV-9 📋 / GV-10 📋** carry the LOW findings (F-4, F-7; and F-5 as *confirm-or-close*, since its mechanism is **plausible but unproven**). **F-8 deliberately got no row** — the Tester retracted it as not reproducible with trusted input. **⚠ Durable discipline, also recorded in § Dependency / ordering notes: any future UAT of this surface must record wall-clock time against the 20-minute blackout cycle**, or the results look random again — that is precisely how this pass came to hypothesise throttling. Until Defect A is fixed, test within ~10 minutes of a `CDP cookie refresh` log line.
>
> **Prior entry — 2026-07-31 (Planner):** **GV-5 UNBLOCKED; reply-ability folded in; GV-7 queued.** (1) **The "wrong tree" concern is DISPROVEN and GV-5 is 📋 again.** `D:\prj\rp-deploy\.git` is a **file** reading `gitdir: D:/prj/RotaryPhone/.git/worktrees/rp-deploy` — it is a detached-HEAD **git worktree**, same object store, same remote. **They are one repository**, so ADR-028 was derived from the deployed objects all along; that also explains the byte-identical files. A Builder has since landed the GV parser fix on that repo's `main` (`627b928`), confirming it as the development origin. The ADR-028 banner now records the investigation **and** its outcome rather than being deleted — the reasoning is worth more than a clean-looking doc. Depends-on restored to **GV-3** alone. (2) **Reply-ability folded into GV-5** (ADR-028 §8): ~a third of inbound SMS is from **non-dialable** senders (numeric short codes, opaque 36-char sender IDs). Classified **client-side** (`GvCounterparty`, mirroring the existing `GvDirection` precedent — no DTO change, no cross-service dependency) and compose is **gated before the POST**, so an un-repliable thread shows a *disabled composer with a reason* instead of their `400 invalid_number` rendered as a red "That number doesn't look right" — the same lie `send_disabled` (§5.1) already taught us not to tell. (3) **GV-7 📋** owns the **display** side, with an explicit instruction to wait for the Tester's live observations rather than design blind.
>
> **Prior entry — 2026-07-31 (Planner):** **⚠ two corrections that change what this file has been asserting.** (1) **GV-5 is now 🔒 BLOCKED.** A Tester confirmed the deployed RotaryPhone tree is **`D:\prj\rp-deploy` @ `0a86898`**, not `D:\prj\RotaryPhone` — which is the tree **ADR-028 was derived from**. The contract must be re-derived before GV-5 is claimable; GV-5 exists *because* GV-3 was built against an anticipated contract, and claiming it against a contract from the wrong tree repeats that mistake one level up. Early signal: all four source files are **byte-identical** across both trees, so expect confirmation rather than rewrite — but source-tree parity is **not** deployed-binary parity, which is exactly what OPS-1 exists to settle. ADR-028 now carries a PROVISIONAL banner. (2) **The "GV Messages read experience ships fully" claim is RETRACTED** here and in `ROADMAP.md`. RotaryPhone's `PositionalGvThreadParser` expects an object root while `alt=protojson` returns arrays, so every real response yields **0 items behind a clean HTTP 200** — **voicemail and SMS read have never returned data against live Google Voice.** Our client is complete and correct; the data never arrives. Honest status: **read UI complete, read data blocked upstream.** Defect + a wrong configured GV number are recorded in § Cross-repo handoffs; both are `rp-deploy`-side and need **no Radio Console change**.
>
> **Prior entry — 2026-07-31 (Planner):** **three items from a live UAT pass on the Ubuntu box.** (1) **ADR-024 §3.3 amended** — the mark-read response table was missing the dark-state **`409 {"error":"markread_disabled"}`** RotaryPhone returns when their `EnableMarkRead=false`; verified live. Our client degrades acceptably but cannot tell "feature dark" from "GV unreachable," so **GV-6 📋** queues the small diagnostic fix. **Rollout order matters:** flip theirs first, confirm the `409` stops, then flip ours. (2) **OPS-1 📋 — build stamp.** Investigating found this is **~80% already built**: the SHA is stamped by `Directory.Build.props`, `Deploy-ToLinux.ps1` already passes `-p:SourceRevisionId` to both publishes and already **`exit 1`s on an API mismatch**, and `Radio.API` already serves `/api/health/version`. The real gap is narrow and is precisely the 2026-07-30 incident: **`Radio.Web` has no version endpoint** (its assembly already carries the SHA — it is just unreadable), and **deploy verifies `radio-api` only**, checking `systemctl is-active` for `radio-web` and nothing more. (3) Two **cross-repo** items routed to RotaryPhone via `docs/prompts/` — see § Cross-repo handoffs. Note the CDP spam has a **concrete, testable root cause**: their `ChromeCdpPort` defaults to **9224**, but nothing on that box listens there.
>
> **Prior entry — 2026-07-30 (Planner):** **GV-5 queued 📋: reconcile the GV SMS send contract** ([ADR-028](../../docs/decisions/2026-07-30-gv-sms-send-contract.md), [plan](../superpowers/plans/2026-07-30-gv-messages-pr5-send-contract.md)). Reading RotaryPhone's as-built endpoint against ours found the divergence is **worse than the logged response-shape mismatch**: our `SendSmsRequest` omits their required **`ToNumber`**, which binds `null` server-side and returns `400 invalid_number` on **every** send — send is **non-functional today**, not merely mis-handled. Two more defects the fast-follow note missed: we have **never subscribed to `SmsSent`**, the only channel outbound messages arrive on (so GV-3's optimistic de-dupe is unreachable dead code), and the taxonomy is **nine** codes, not the eight logged (`invalid_text` was missing). **No external blocker** — their endpoint is shipped, and their `EnableSmsSend=false` returns `409 send_disabled`, which GV-5 handles as a first-class availability state. GV-5 merges as a **user-visible no-op** (`SendEnabled` stays `false`).
>
> **Prior entry — 2026-07-30 (Builder):** **GV Messages READ experience complete: GV-4 ✅ PR #441 merged.** Durable read-state (GV write-through, ADR-024) now ships behind `RotaryPhone:Gv:MarkReadEnabled` (**default off — zero user-visible change until flipped**). PR #441 had been parked since 2026-06-21 and was merged forward onto current `main` (44 commits: PR #456 feed-row polish + contact-name resolution, the phone dark-theme/scrollbar pass, PR #460 bell-failure surfacing). Reconciliation was clean — the row-polish rewrite re-projects its feed inline per render and reads `IsRead`/`HasUnread` live off the DTOs the reconciler mutates, so the unread annotation lands in the current markup unchanged. `Radio.Web.Tests` **846 passed / 0 failed**.
>
> **RotaryPhone is no longer owner-HELD.** They have since shipped `GvVoicemailController.MarkRead` (`POST /api/gvbridge/voicemail/{id}/read`), `GvSmsController.MarkThreadRead` (`POST /api/gvbridge/sms/threads/{threadId}/read`), `ReadStateChangedDto` + the unconditional `NotifyReadStateChanged` broadcast, **and** `POST /api/gvbridge/sms/send`. Routes verified to match our call sites exactly. **Both sides are now dark by config only** — theirs `GVBridge:EnableMarkRead=false` (+ `EnableSmsSend=false`, `AllowMarkUnread=false`), ours `RotaryPhone:Gv:MarkReadEnabled=false` (+ `SendEnabled=false`). Lighting up mark-read is now a **two-side config flip, no build wait**. SMS **send is unblocked on the endpoint** (was the last external blocker) — but send wiring remains out of scope here; see fast-follows for the response-shape mismatch to resolve first. NU1903 SQLite blocker cleared (ADR-023, PR #438).

---

### AUD-2 — One key per source: four primary sources registered under a minted key and were addressed by `IAudioSource.Id`, so gain and ducking missed silently.

| Field | Value |
|---|---|
| Status | ✅ [#642](https://github.com/mmackelprang/RTest/pull/642) |
| Plan | [`AUD-2-one-key-per-source.md`](../design/plans/AUD-2-one-key-per-source.md) |
| Spec / handoff | _no spec doc — the diagnosis was in the dossier_ · `CLAUDE.md` § Architecture (ducking as a core pattern) · [`PHN-2` SOUND UAT 2026-09-09](../uat/2026-09-09-phn2-sound-uat/RESULT.md) |
| Depends on | — _(none. The "same root as AUD-4 — prefer AUD-2 FIRST" note was FALSIFIED 2026-09-06 and removed, not softened; they were unrelated bugs.)_ |
| Branch | `fix/sdr-playback-id-ducking-gain` _(the name says SDR; the scope was four source types across three files)_ |

**Detail: [`queue/AUD-2.md`](AUD-2.md)** — the mechanism, the 2026-09-05 `team-debugger` confirmation, and the 2026-09-08 live owner observation.

⭐ **THE ROW WAS CONFIRMED BY THE OWNER'S EAR BEFORE IT WAS BUILT, AND THAT IS WHY IT SHIPPED WHEN IT DID.** It had sat 📋 since 2026-08-11 on a code read plus a single log line. On 2026-09-09 the owner ran `PHN-2`'s nine `SOUND` checks at the cabinet and heard **no ducking on two independent paths** — a voicemail over the radio and a TTS text over the radio — with the radio audibly playing throughout. ⛔ **The suite was green the whole time**, and nine automated checks would have reported nothing.

**The mechanism.** `_duckingMultipliers[sourceId] = multiplier` is an **indexer**: it creates the key it is given and never throws. `AudioManager` wrote to `Radio-<32 hex>` while `SDRRadioAudioSource` had registered under `sdr-radio-<32 hex>`, so the multiplier landed on a key nothing read — no exception, no log, no return value. `$"usb-capture-{Id:N}"` was a miss rather than a near-miss for a second reason: `Id` is a `string`, `string` is not `IFormattable`, so the `:N` was silently ignored and the result *contained* the Id without equalling it.

**Fixed at three sites covering four `AudioSourceType`s across five concrete classes:** `SDRRadioAudioSource.cs`, `USBAudioSourceBase.cs` (inherited by `RadioAudioSource`, `VinylAudioSource`, `GenericUSBAudioSource`) and `FilePlayerAudioSource.cs`. `BluetoothAudioSource` and `TestToneAudioSource` already used `Id`; `AudioFileEventSource` mints its own key and is **correct to**, because `AudioManager` addresses only primary sources.

⭐ **Bluetooth had this exact bug and was fixed alone by `2bbd0eb5` on 2026-03-02 — that fix pinned nothing, so the same shape survived in four more source types for six months.** `PlaybackKeyLintTests` is the pin that fix should have carried: two rules (the assignment, and the call site for sources with no `_playbackId` field) with a vacuity guard on each.

**The second half, which was not in the row.** `SetGainOffset` logged *"Applied gain offset …"* unconditionally, immediately after a lookup that may have matched nothing — the `CLAUDE.md` § *Pre-Merge Review* class. The four setters now return whether they reached a live player or component; `AudioManager` turns a miss on a `Playing` source into a `Warning`, gated on `TransitionComplete` so a duck cycle costs at most two journald lines rather than 37; and *"Ducking ended: volume restored"* became `volumeRestored={Restored}`, reported rather than asserted.

⚠ **UAT WAS NOT DISCHARGED BY THIS PR AND THE PR SAID SO.** The unit tests assert that a key which matches moves a registered component's `Volume` and that a key which diverges does not; the lint pins the key. **Neither can hear anything.** The audible gate is `PHN-2` §3 U1 re-run at the cabinet.

⚠ **Two pre-existing defects were surfaced and deliberately NOT fixed**, both adjacent to the changed lines: switching source during an active duck leaves the new source at full volume (`StopAsync` removes the multiplier before registration reads it back — and this fix makes it *observable* for the first time), and `_duckingMultipliers` is read outside `_playersLock` at four registration sites.

⭐ **Both pre-merge reviewers found the same irony, independently: the PR shipped two overclaiming comments inside the PR about overclaiming comments.** A warning asserted *"the playback key and its Id have diverged"* on a condition that does not establish it — four paths reach `Playing` with nothing registered and nothing diverged — and the lint called a defensive regex guard "load-bearing" while being wrong about the count, the anchors and the mechanism. Both were corrected before merge. **A third instance appeared during the fix itself**: the corrected line-number anchors had already shifted again by the time they were typed, because the same commit was editing those files. The self-referential anchors are now symbol names.

---

### PHN-10 — Nothing can stop a voicemail: the teardown's first statement disarmed the guard its last statements depended on.

| Field | Value |
|---|---|
| Status | ✅ [#649](https://github.com/mmackelprang/RTest/pull/649) — **owner UAT PASSED at the cabinet 2026-09-10** |
| Plan | [`PHN-10-nothing-can-stop-a-voicemail.md`](../design/plans/PHN-10-nothing-can-stop-a-voicemail.md) |
| Spec / handoff | _no spec doc_ · **ADR-029 §6.2 rule 1** (attended vs attended → **replace**) · [`PHN-2` SOUND UAT 2026-09-09](../uat/2026-09-09-phn2-sound-uat/RESULT.md) checks #10 and #11 |
| Depends on | — _(none. ⛔ **`PHN-1f` was FALSIFIED as a dependency** — attended playback registers at priority **6**, `PreemptAtPriority` is **8**, so the queue's predicate can never see a voicemail as a blocker. The row's premise that "`PHN-1f` shipped the queue that was supposed to prevent this" was wrong.)_ |
| Branch | `fix/phn-10-nothing-can-stop-a-voicemail` |

**Detail: [`queue/PHN-10.md`](PHN-10.md)**

**The mechanism.** `TearDownAsync`'s **first** statement disarmed the guard its **last** statements depended on. `playback.Cancel()` cancelled `_playbackCts` (linked over that token); `AwaitCompletionAsync`'s filter did not swallow it; `PlayWithSoundFlowAsync`'s `catch (OperationCanceledException)` set `_isPlaybackActive = false` **while stopping nothing** — its comment said `// Playback was stopped`, and it had not been. `StopCoreAsync` and `DisposeAsyncCore` then both skipped `SoundFlowPlaybackService.StopAsync`, the only call performing `MasterMixer.RemoveComponent`. A **500 ms** `DuckingReleaseMs` fade sat between the cancel and the guard read, making it **deterministic, not racy**. `TTSEventSource` called the same stop **unconditionally** — that asymmetry was the entire bug. The fix deletes a conjunct from two guards and wraps in try/catch: **no queue, no arbitration, no new state.**

⭐ **THE OWNER'S RULING WAS THE SPECIFICATION, NOT A CONSTRAINT TO DESIGN AROUND.** The row was filed with two behaviours and an explicit note that only one was certainly wrong. The owner ruled at the cabinet that **a second TTS interrupting the first is CORRECT**. That collapsed the row: the two paths are **one behaviour** — same method, slot, priority and ADR rule — and the fix preserves TTS preemption **by adding nothing**.

⛔ **AND IT RETIRED A VERIFICATION CRITERION THAT WOULD HAVE GATED ON THE WRONG BEHAVIOUR.** The row and this coordinator's dispatch both said *"assert the PRESENCE of serialisation — the second waits, then plays."* **ADR-029 §6.2 rule 1 says the opposite:** attended vs attended → **replace**, because *"queueing behind 40 seconds of voicemail would be baffling."* **A build where the second voicemail waits satisfies that criterion and violates the ADR.** Caught by the Planner, not by review.

## ⛔ THE BLAST-RADIUS CLAIM WAS OVERSTATED, AND AN ACCIDENT PROVED IT

The plan claimed the **Stop button, doorbell preemption, `MaxPlaybackSeconds` (ADR §7.1's "THE guarantee"), the `/sleep` edges and the last-circuit backstop** all funnelled through the one disarmed guard. **This coordinator re-tiered the row to P0 on that breadth.**

⚠ **Two of the five demonstrably worked WITHOUT the fix.** The owner ran the four-part UAT against a box still on the **previous build** — the coordinator had offered to deploy, asked "say when", and never closed the loop. Measured on the **unfixed** binary:

| Check | Plan predicted | Measured pre-fix |
|---|---|---|
| U3 Stop button | broken, "never once checked" | ✅ **PASSED** |
| U4 Doorbell preempt + ducking release | "would have FAILED for this same cause" | ✅ **PASSED** |
| U1 Two voicemails | broken | ⛔ FAILED (correct — defect present) |
| U2 TTS preemption | works | ✅ PASSED |

**So the mechanism was real and the scope was not.** Stop and doorbell reach the stop by a route that does not pass through that guard.

⭐ **THE ACCIDENT WAS WORTH MORE THAN THE CLEAN RUN WOULD HAVE BEEN.** Had the deploy happened on time, all four checks would have passed against the fix, and the overstated scope claim would have entered the record as **verified**. Failing to deploy bought a **pre-fix baseline** — the one control nobody ever schedules. **The general form, now house practice: when you discover you tested the wrong build, READ THE RESULTS BEFORE DISCARDING THEM.**

⚠ **A second inference, also wrong, in the opposite direction.** From "U3 and U4 passed pre-fix" the coordinator reasoned the guard was probably not on the voicemail path either, and told the owner the fix was at *less than even odds*. **It was on the voicemail path.** The observation supported a narrower claim than was drawn from it — the same failure shape as the day's others, merely pessimistic rather than optimistic.

**Owner UAT, 2026-09-10, on `914748f`: U1 PASSED, U2 PASSED.** Two voicemails now replace rather than overlap, and the owner independently verified **both directions** of cross-type preemption — TTS interrupts voicemail, voicemail interrupts TTS — which is more than was asked and is exactly what a naive fix would have broken silently.

⭐ **`PHN-2` check #10 (doorbell) was discharged in the same arc, from `DEFERRED`, with no doorbell hardware — triggerable by `curl`.** It had been deferred since the original sitting as the only check exercising preemption *and* ducking release together.

⚠ **Three plan claims were found false by the Builder and are recorded rather than quietly dropped:** `C-911`'s "closes this window as a by-product" (it does not — that is a *registration ordering* problem in `SoundFlowPlaybackService`, filed as `FUTURE-WORK` 37 with reachability explicitly **unmeasured**); "provably dead" for the dispose guard (the join swallows both `TimeoutException` and `OperationCanceledException`, so it was dead for a different reason); and §0.6 listing `AudioSourceBase.cs` among files "not modified" while Task 4 directed an edit to it.

⚠ **A regression lint shipped with a hole exactly where it mattered**, caught by review rather than by the Builder: a brace-less `if (flag) Stop();` defeated the walk entirely — **and that style is already idiomatic in the directory the lint scans**, so four call sites could have been de-braced with the lint still green.

⛔ **WHY THIS ENTRY CARRIES ITS OWN FALSE JUSTIFICATION RATHER THAN QUIETLY DROPPING IT — A ROW THAT SHIPPED SUCCESSFULLY ON PARTLY-FALSE REASONING IS MORE DANGEROUS THAN ONE THAT FAILED.** The fix was right; the **priority call rested on something untrue**. The row now sits in the record as a **success**, and the next person cites it as precedent — *"we P0'd this class of guard defect before and it shipped clean"* — inheriting the false half **with no signal that it was false**. ⭐ **A failed row gets re-examined. A successful one does not.** A correct outcome retrospectively launders the reasoning that produced it, and nothing in the outcome distinguishes a sound rationale from a lucky one. *(Framing contributed by the RotaryPhone session, 2026-09-10.)*

---

### AUD-10 — Pausing on the phone destroyed the A2DP node, and our stream stayed bound to a serial that never came back.

| Field | Value |
|---|---|
| Status | ✅ [#663](https://github.com/mmackelprang/RTest/pull/663) (squash `85cb4620`) — **owner UAT PASSED at the cabinet 2026-09-25: 3 of 3 pause/resume cycles restored audio with no reconnect** |
| Plan | [`AUD-10-the-node-that-comes-back-under-a-new-serial.md`](../design/plans/AUD-10-the-node-that-comes-back-under-a-new-serial.md) — **shipped as ONE PR with `AUD-11`** |
| Spec / handoff | _no spec doc_ · root cause measured 2026-09-25 with a 1 Hz node/link/transport recorder |
| Depends on | — |
| Branch | `fix/aud-10-follow-the-bt-node` |

**Detail: [`queue/AUD-10.md`](AUD-10.md)** — the root-cause run, the wrong-event-table finding, and the UAT table.

**The mechanism.** PipeWire removes the dynamic A2DP node when the transport goes `idle` and recreates it on resume under the same name with a **new `object.serial`**; the stream was bound by serial, so it fell to the line-in (`AUD-11`) and the recreated node was never linked, never acquired, and died ~4 s later. The fix parks the stream on node loss and re-binds on node appearance — **5–11 ms** at the cabinet, transport `pending → active` each time.

⛔ **TWO DEFECTS SAT UNDER THE ONE THE ROW NAMED, AND THE SECOND WAS FOUND ONLY ON THE BOX.** The registry filter expected `.a2dp-source` names the appliance never produces (found in planning), **and** the listener was registered with `pw_proxy_add_listener` — proxy events — so no registry global had ever been delivered while `IsHealthy` read `true` (found post-deploy with a phone-free fake-node check, fixed in `97b6b4e`). Fixing only the first would have shipped a re-bind that could never fire. ⭐ **Run the fake-node check before any sitting on this path** — `IsHealthy` is not evidence.

⚠ **The one failed cycle in the sitting was `AUD-30`** (RotaryPhone refusing the Pixel on `hci1`, read by us as our disconnect, 318/347 ms later, two for two). Not this row.

---

### AUD-11 — The BT capture stream silently re-linked to the built-in line-in when its target disappeared.

| Field | Value |
|---|---|
| Status | ✅ [#663](https://github.com/mmackelprang/RTest/pull/663) (squash `85cb4620`) — shipped with `AUD-10`; **verified at the cabinet 2026-09-25: `radio-bt-stream` was never linked to `alsa_input…` across four pauses** |
| Plan | [`AUD-11-the-capture-that-recorded-the-wrong-jack.md`](../design/plans/AUD-11-the-capture-that-recorded-the-wrong-jack.md) — ⛔ amended by the `AUD-10` plan (its §1.2 re-arm claim was false) |
| Spec / handoff | _no spec doc_ |
| Depends on | — |
| Branch | `fix/aud-10-follow-the-bt-node` |

**Detail: [`queue/AUD-11.md`](AUD-11.md)**

`node.dont-reconnect` plus a teardown-and-park on node loss: the only state in which the wrong jack is impossible is the state with no stream. Health now reports `Degraded / WaitingForCaptureNode` while parked instead of `Healthy`.

---

### AUD-24 — The seek bar did not move the audio, and the clock reported a position the player was not at.

| Field | Value |
|---|---|
| Status | ✅ [#653](https://github.com/mmackelprang/RTest/pull/653) (squash `9ca42590`) — **owner UAT PASSED at the cabinet 2026-09-10: the seek reaches the engine and the audio moves** (recorded in `5e07559d`, [#655](https://github.com/mmackelprang/RTest/pull/655)) |
| Plan | [`AUD-24-the-seek-that-only-moved-the-readout.md`](../design/plans/AUD-24-the-seek-that-only-moved-the-readout.md) |
| Spec / handoff | _spec is §0 of the plan_ · ADR-029 §14 Q3/Q4 · [`PHN-2` SOUND UAT 2026-09-09](../uat/2026-09-09-phn2-sound-uat/RESULT.md) check #1 / §3 U5 |
| Depends on | — |
| Branch | `fix/aud-24-seek-does-not-reposition` |

**Detail: [`queue/AUD-24.md`](AUD-24.md)** — the layer, the five premises that did not hold, the owner's resume ruling, and three corrections to the plan found while shipping it.

**The mechanism.** `FilePlayerAudioSource.SeekCoreAsync` range-checked, assigned `_position`, logged *"Seeked to {Position}"* and returned — **it never called the audio engine**, though `SoundFlowPlaybackService.Seek` existed and the sibling voicemail source used it correctly. `Position` read back the same field, so the clock looked honest while the audio never moved. The fix makes the engine call and checks its `bool`; the queue-restore resume that it would have switched on for free was **guarded by owner ruling** (see the dossier).

⛔ **`AUD-28` IS THIS ROW'S REGRESSION.** Before the fix a drag had no audio effect and could not stutter; now every intermediate slider value reaches the engine, so scrubbing stutters. The slider always emitted continuously — the fix made that audible for the first time. Tracked as its own row, not as a failure of this one.

⚠ **`PHN-2` §3 U5 AS SPECIFIED (voicemail + TAP the bar) is still not recorded as run.** The recorded UAT pass is the file-player drag, which is where the defect was. The plan scheduled the voicemail-tap path (`AudioFileEventSource`, believed correct) as its **U2**, and no U2 result is recorded — see the 2026-09-10 correction in the UAT record. **Archiving this row does not discharge U5.**

---

### AUD-30 — A phantom "disconnected" tore down healthy BT audio whenever RotaryPhone refused the Pixel on its own adapter.

| Field | Value |
|---|---|
| Status | ✅ [#666](https://github.com/mmackelprang/RTest/pull/666) (squash `1496c5e0`) — **owner UAT PASSED at the cabinet 2026-09-25, 4 of 4 box-checklist steps** |
| Plan | _no plan doc — the dossier carried the measured mechanism_ · shipped as ONE PR with `AUD-31` |
| Spec / handoff | cross-service: RotaryPhone boundary-doc Change Log, [RotaryPhone #91](https://github.com/mmackelprang/RotaryPhone/pull/91) |
| Depends on | — |
| Branch | `fix/aud-30-31-scope-device-objects-to-adapter` |

**Detail: [`queue/AUD-30.md`](AUD-30.md)** — the two-for-two cross-service timestamps and the UAT table.

**The mechanism.** `LinuxBluetoothService` accepted `org.bluez.Device1` objects under **any** adapter; the adapter filter only chose the adapter. RotaryPhone owns `hci1`; its `BLOCKED … refusing on /org/bluez/hci1` flipped `Connected=false` on an `hci1` object for the same phone, which we read as OUR disconnect (reason `Unknown` — our mgmt monitor watches only our controller; the 318/347 ms lag is its 300 ms reason poll timing out) and tore down playing A2DP. The fix scopes every device-object path to the selected adapter with a segment-safe prefix, makes adapter selection an exact match (the old `StartsWith` let `hci1` select `hci10`), fails closed with no adapter, and logs `{ObjectPath}` on connect/disconnect/evict.

⛔ **THE REVIEW CAUGHT A HIGH THAT NO UNIT TEST COULD:** `StopAsync` never cleared `_adapter`, so a UI Disable/Enable would have left every device ignored. Fixed, and proven at the cabinet — `Selected preferred Bluetooth adapter … at /org/bluez/hci0` after `POST /api/bluetooth/stop` + `start`. ⚠ `bluetoothctl power off/on` does NOT exercise that path.

⚠ **Deferred, boundary material:** the BlueZ pairing agent is per-bus and may answer for `hci1` devices; RotaryPhone accepts HFP on `hci0` (asked in RotaryPhone #91).

---

### AUD-31 — A phantom "removed from BlueZ" for the phone we were streaming from.

| Field | Value |
|---|---|
| Status | ✅ [#666](https://github.com/mmackelprang/RTest/pull/666) (squash `1496c5e0`) — shipped with `AUD-30`; no `removed from BlueZ` for the Pixel in the 2026-09-25 22:55–23:03 sitting |
| Plan | _see `AUD-30`_ |
| Spec / handoff | _no spec doc_ |
| Depends on | — |
| Branch | `fix/aud-30-31-scope-device-objects-to-adapter` |

**Detail: [`queue/AUD-31.md`](AUD-31.md)**

⛔ **The row overstated its own risk, and the Builder corrected it:** the caches are keyed by object path, so the `hci1` removal evicted only a *second* entry for the same MAC — the `hci0` entry and its watcher were never touched. The unrecorded blast radius was elsewhere: address-first-match lookups (`FindDevicePath`, `ConnectedDevice`) could have pointed UI connect/disconnect, the reconnect loop and unpair at RotaryPhone's object. The same scoping closes it.

### UI-10 — The Blazor circuit timed out every ~30 seconds (in fact the visualization-hub connection, racing its keepalive).

| Field | Value |
|---|---|
| Status | ✅ [#705](https://github.com/mmackelprang/RTest/pull/705) — owner-requested 24 h check 2026-09-29: **0** `Visualization hub reconnecting` lines in `radio-web`'s journal since the current build started (2026-09-28 16:57:59 → 2026-09-29 11:00, ~18 h), against 535/day before and 116 in the 5 h preceding that restart. The raw `--since '-24h'` count (116) is entirely pre-restart |
| Plan | _plan TBD — ⚠ **cheapest thing first**: check `ServerTimeout ≥ 2 × KeepAliveInterval`, the commonest cause. Then establish whether it is the kiosk, the network or the server, and whether the reconnect overlay ever appears on the panel_ · ⚠ **a unit test cannot show a wall-clock symptom on a live box** — baseline `grep -c 'Server timeout'` per day BEFORE changing anything, so "it improved" is a comparison not an impression |
| Spec / handoff | _no spec doc — measured in `radio-web`'s log 2026-09-08; **continued after the upstream GV fix at 15:31**, so it is a standing condition rather than a symptom of that outage. 30000 ms is the SignalR client default, so this is the **Blazor Server circuit**, not a GV call_ |
| Depends on | — _(no row dependency. ⚠ **May be upstream of `GV-12`** — a dead circuit cannot refetch. ⚠ **Check correlation with `AUD-18`** — same box, and `CLAUDE.md` records log volume correlating with audible distortion; both could be resource pressure. **Check, do not assume** — two rows blaming each other is worse than two independent rows.)_ |
| Branch | `fix/ui-10-blazor-circuit-timeout` |

**Detail: [`queue/UI-10.md`](UI-10.md)**

✅🔬 **SHIPPED 2026-09-28 as [#705](https://github.com/mmackelprang/RTest/pull/705)** — root cause: API `KeepAliveInterval` 30 s = client `ServerTimeout` 30 s; the visualization-hub connection (not the Blazor circuit) raced its keepalive, 535×/day. Now 15 s. Listed until the post-deploy 30-min count is recorded. *Original:* ⭐ **NEW 2026-09-08 — the Blazor circuit times out every ~30 s.** `System.TimeoutException: Server timeout (30000.00ms)` repeatedly, plus a `JSDisconnectedException`. **Ours entirely** — RotaryPhone touched neither service. — [detail](UI-10.md)

### ENC-22 — Power the panel off after a period in sleep; any knob wakes it.

| Field | Value |
|---|---|
| Status | ✅ [#707](https://github.com/mmackelprang/RTest/pull/707) — owner UAT passed 2026-09-29 ([`RETURN-CHECKLIST.md`](../uat/RETURN-CHECKLIST.md) §4: physical knob-while-dark, `ExecStopPost` backstop, enable, real wake, overnight) |
| Plan | _plan TBD — timer keyed on `IsSleepScreenVisible` (both sleep entries, gotcha #9); Mutter `PowerSaveMode`, NOT the retained ScreenSaver-route `SetDisplayPowerAsync`; wake = `ConsumeAndWake`. ⛔ **Safety rules are part of the row, not follow-ups:** never power off with the encoder absent; encoder lost while dark → power on; power on at `radio-api` start and in `ExecStopPost=`. First task: confirm a physical knob event arrives while dark_ · ⛔ **NOT auto-mergeable** — a wrong edge leaves a sealed cabinet dark |
| Spec / handoff | _feasibility measured 2026-09-28 — see the dossier_ |
| Depends on | — |
| Branch | `feat/enc-22-panel-power-off` |

**Detail: [`queue/ENC-22.md`](ENC-22.md)**

✅🔬 **SHIPPED 2026-09-28 as [#707](https://github.com/mmackelprang/RTest/pull/707), OFF BY DEFAULT (`Sleep:PanelOffAfterMinutes = 0`); harness UAT (a)–(f) passed on `radio`; the physical knob-while-dark check and the enable step are in [`OWNER-REVIEW.md`](../uat/OWNER-REVIEW.md) Phase 2g.** 🟠 NEW 2026-09-28 (owner request, GA) — after a period in sleep, power the panel off; any knob turn or press wakes it.** Feasibility **measured on `radio` the same day**: Mutter `PowerSaveMode` set from a service-like environment powers the panel fully off (`dpms=Off`, stable 20/20 s, no oscillation) and back on; **the encoder stays on USB and connected while dark** (`3-2.3`, `hidraw4`, API `isConnected:true`) because it hangs off a hub the panel does not power; touch drops off as ENC-15 found, so **knobs are the only wake source**. ⚠ Reinstates `ENC-6`'s withdrawn blanking half for the knob-only design. — [detail](ENC-22.md)

### AUD-15 — The BT audio buffer ran near empty; the fix primes it on real audio and holds it with closed-loop resampler control.

| Field | Value |
|---|---|
| Status | ✅ [#714](https://github.com/mmackelprang/RTest/pull/714) (squash `28d5a1b`) — owner UAT 2026-09-29: no mid-song dropouts; all remaining underruns are the phone pausing at track changes (now logged at Debug) |
| Plan | [`AUD-15-the-buffer-that-runs-empty.md`](../design/plans/AUD-15-the-buffer-that-runs-empty.md) · **2 d + a ≥30 min box session with the owner present** (onset is ~12 min) · ⛔ **NOT auto-mergeable** — the fix continuously changes the sample rate of live audio and a wrong gain or sign detunes the music rather than failing loudly · ⚠ **the plan DISPROVED this row's headline**: the lock is a red herring (375-quantum ring), `buffer: 0/384000` is a tautology, and the cause is an open-loop resampler whose `SetRatio` has zero callers |
| Spec / handoff | _no spec doc — measured on `radio` 2026-09-07; log evidence in the dossier_ · `CLAUDE.md` § PipeWire Quantum Tuning |
| Depends on | — _(no row dependency. ⚠ **NOT the same defect as `AUD-10`** (transport dies on pause) **nor the RotaryPhone HFP disconnect** found in the same logs — same day, same journal, three different problems. Touches the live audio path; **not auto-mergeable**.)_ |
| Branch | — |

**Detail: [`queue/AUD-15.md`](AUD-15.md)**

⭐ **NEW 2026-09-07 — the BT audio ring buffer runs EMPTY (`buffer: 0/384000`), 55 underruns and climbing, substituting silence into playback.** PipeWire `OnProcess` execution reaches **14.2 ms** against a 10.67 ms quantum. — [detail](AUD-15.md)

### AUD-79 — Cast audio alternated 21 ms of music with 21 ms of silence ("underwater").

| Field | Value |
|---|---|
| Status | ✅ [#718](https://github.com/mmackelprang/RTest/pull/718) (squash `56b6639`) — box re-measure 2026-09-29: tap writer 0.967× → 0.999×, 1,024-frame zero runs 70/3 s → 0; owner: *"I haven't heard the 'underwater' audio for the last couple of minutes. This is a definite improvement."* |
| Plan | _fix shipped: pooled in-order flush queue in `BufferedTapModifier`; readers wait for data, keep-alive silence only after 250 ms writer idle_ |
| Spec / handoff | _no spec doc — owner report 2026-09-29_ |
| Depends on | — |
| Branch | `fix/aud-79-cast-underwater` |

**Detail: [`queue/AUD-79.md`](AUD-79.md)**

🟠 **NEW 2026-09-29 (owner report) — Bluetooth cast to a speaker sounded "underwater": the Cast stream alternated 21 ms of music with 21 ms of digital silence.** Measured by recording the Cast tap on the box: exact 1,024-frame audio/zero alternation, reader at 2.00× real time, writer at 0.967×. `BufferedTapModifier` dropped a batch whenever the previous ThreadPool flush had not run within 21 ms; `TappedOutputStream` spliced 4,096 bytes of keep-alive silence into the stream on every reader catch-up. — [detail](AUD-79.md)

### AUD-27 — Album art "vanishing on pause" did not reproduce; closed with a 1 Hz polling run across phone and console pauses.

| Field | Value |
|---|---|
| Status | ✅ closed, no code change — 2026-09-29 owner-driven run on `2006974`: title/artist/art unchanged across a 45 s phone pause and a 53 s console pause (0 of ~150 samples differ). The original sighting is best explained by pausing before identification had landed. |
| Plan | _plan TBD — ⚠ **establish WHICH LAYER clears it before designing**: the source clearing its own metadata on `Paused`, `AudioStateUpdateService` broadcasting a cleared DTO, or the Web layer discarding on state change — **three different fixes** · ⚠ **Is pause distinguishable from stop at that layer?** If one path serves both, this is a **contract question** (*what does pause mean for metadata?*), not a bug fix — **say which** · ⚠ **Does resume restore it?** UNTESTED. Returns on resume = display lifetime; does not = something destroyed. **Different fixes** · ⛔ **Do not assume the scope from the symptom that was noticed** — `AUD-24` was reported as a seek defect and the same field carried the clock_ · ⛔ **NOT auto-mergeable** — user-visible audio surface |
| Spec / handoff | _no spec doc — ⛔ **THIS IS A THIRD MECHANISM; DO NOT FOLD IT INTO `AUD-1` OR `AUD-17`.** `AUD-1` = Shazam **overwrites** correct AVRCP metadata (confirmed live the same day); `AUD-17` = the AVRCP **cover-art path** has never worked; **this row = art that SUCCESSFULLY LANDED is DISCARDED on pause** · ⭐ **`AUD-1` and this row act in OPPOSITE directions on the same field** — one writes metadata that should not have been written, the other erases metadata that should have been kept. **A fix for either that does not name the other risks trading one for the other** · ⭐ **Assert the PRESENCE of retained metadata across a pause** — read `albumArtUrl` before and after and assert unchanged; ⚠ **"pause did not throw" passes today** · ⚠ **Beware a vacuous run**: if fingerprinting has not landed, `albumArtUrl` is the placeholder both sides and the assertion passes on a broken build — **wait for the identification, THEN pause**_ |
| Depends on | — _(no row dependency. ⚠ **Related to but distinct from `AUD-1` and `AUD-17`** — see the three-mechanism table in the dossier.)_ |
| Branch | — |

**Detail: [`queue/AUD-27.md`](AUD-27.md)**

🟠 **NEW 2026-09-10 — album art appears on identification, then VANISHES the instant pause is pressed.** Owner UAT: *"album art appears after ~20 seconds of playing, but disappears **immediately** when pause is pressed."* ⭐ **The appearing half is CONFIRMED WORKING** — `Cover art found for 'Heart and Soul' … /api/albumart/0f924e4c2dd0504e.jpg` captured live. **It is the disappearing half that is the defect: pausing is not stopping, and the metadata is still true of what is loaded.** — [detail](AUD-27.md)

### AUD-14 — A stale AVRCP watcher survived player re-attach; a removed `MediaPlayer1` now releases the attachment.

| Field | Value |
|---|---|
| Status | ✅ [#726](https://github.com/mmackelprang/RTest/pull/726) (squash `b64c8cd`) — merged and deployed 2026-09-30; both services verified by SHA `b64c8cd`, kiosk live. Owner UAT 2026-09-30 (pause 30 s+ and resume, then disconnect/reconnect while playing): *"Re-attach worked fine."* |
| Plan | _plan TBD_ · ⛔ **NOT auto-mergeable** — live audio path on a device event; UAT needs the owner's phone |
| Spec / handoff | _no spec doc — found by the `AUD-12` investigation, argued for its own row in that plan's §7.1_ · `LinuxBluetoothService.cs:2536-2542`, `:929-932` · a 2026-07-16 note already records the missing `InterfacesRemoved` cleanup |
| Depends on | — _(no row dependency, and **`AUD-12` must NOT wait for it.** This is *why* `AUD-12` ships `(State == Stopped && HasCapturePath)` rather than bare `Stopped`; if this lands first that guard becomes belt-and-braces rather than load-bearing.)_ |
| Branch | — |

**Detail: [`queue/AUD-14.md`](AUD-14.md)**

🔬 **BUILT 2026-09-29 on `fix/aud-14-stale-avrcp-watcher`, deployed to `radio` for UAT but NOT merged (live audio path; needs the owner's phone): a removed `MediaPlayer1` at the attached path now disposes the watcher and clears the attachment, so a re-added `player0` gets a full attach. UAT steps in the dossier.** ⭐ **NEW 2026-09-06 — a stale AVRCP watcher survives player re-attach and can raise `Playing` against a torn-down source.** The dedup at `:2539` returns *above* the `Dispose()` at `:2542`, and `OnInterfaceRemoved` never nulls `_mediaPlayer`. — [detail](AUD-14.md)

### AUD-5 — A Cast connection that was no longer current could persist its volume as the system master volume.

| Field | Value |
|---|---|
| Status | ✅ [#725](https://github.com/mmackelprang/RTest/pull/725) (squash `1bb8b34`, with `AUD-80` and `UI-15`) — owner Cast-volume UAT 2026-09-30 ([`RETURN-CHECKLIST.md`](../uat/RETURN-CHECKLIST.md) evening batch §C): *"Cast volume works now."* |
| Plan | [`AUD-5-stale-cast-volume-persists-as-master.md`](../design/plans/AUD-5-stale-cast-volume-persists-as-master.md) · **0.5 d** · **both halves** (generation re-check + subscriber ignoring `IsInitialSync`) · ⚠ **run the plan's Task 1 forensic log read BEFORE the code lands** — Task 3 retires the message it greps for |
| Spec / handoff | _no spec doc — the diagnosis is in this row_ · **provenance: PR #473's pre-merge review**, which found it while checking whether #473's own comment was true · the mechanism is now documented in-tree at [`GoogleCastOutput.cs:95-104`](../../src/Radio.Infrastructure/Audio/Outputs/GoogleCastOutput.cs) · origin commit `b420edc` (2026-02-11) |
| Depends on | — _(no row dependency; claimable now. **⚠ Touches `GoogleCastOutput.cs`, which PR #473 (`0870410`) reflowed: its header comment grew by exactly +66 lines, so EVERY anchor below `:32` in that file moved +66.** The citations in **this** row are already post-#473 and verified; any citation copied from the **`AUD-3`** row is pre-#473 and is not. Also touches `AudioStateUpdateService.cs`, which no other row claims. **No file overlap with `AUD-1`, `AUD-2` or `AUD-4`**, so it can run alongside any of them.)_ |
| Branch | `fix/cast-initial-volume-sync-generation-check` |

**Detail: [`queue/AUD-5.md`](AUD-5.md)**

✅🔬 **SHIPPED 2026-09-29 with `AUD-80`: the listener ignores initial-sync events (the load-bearing half) and `GoogleCastOutput` re-checks the connection generation before firing. Task 1 forensic read: 3 `initial: true` lines, all 2026-09-29 (Serilog writes lower case; the plan's `True` grep finds 0).** **A Cast connection that is no longer current can persist its volume as the system master volume.** — [detail](AUD-5.md)

### AUD-80 — Reconnecting to a Cast device did not keep the volume; the speaker now gets its own remembered level back.

| Field | Value |
|---|---|
| Status | ✅ [#725](https://github.com/mmackelprang/RTest/pull/725) (squash `1bb8b34`, with `AUD-5` and `UI-15`) — owner Cast-volume UAT 2026-09-30: *"Cast volume works now."* Box cleanup done 2026-09-30: after a verified `.backup` (`/opt/radio-console/data/config/configuration.db.bak-20260930-aud80`, `integrity_check` ok, 134 rows), deleted exactly the three stale rows `audiopreferences:masterVolume` (75), `audiopreferences:currentOutput` (empty) and `audiopreferences:currentSource` (Radio), all dated 2026-03-10; 131 rows remain. `Key` is `TEXT PRIMARY KEY` with the default (BINARY, case-sensitive) collation, verified before deleting, so the live `AudioPreferences:*` keys were untouched. `audiopreferences:hiddenSources` kept deliberately. Follow-up: `AUD-81` (owner ruled 2026-09-30 that the console volume should drive the Cast speaker) |
| Plan | _plan TBD — remember volume per Cast device (fallback: master), push it on connect; de-duplicate the case-split keys; design with `AUD-5`_ |
| Spec / handoff | _no spec doc — owner request 2026-09-29_ |
| Depends on | `AUD-5` |
| Branch | `fix/aud-80-cast-volume-restore` |

**Detail: [`queue/AUD-80.md`](AUD-80.md)**

✅🔬 **SHIPPED 2026-09-29. Real cause of "always loud": every connect pushed `GoogleCast.DefaultVolume` (70 %) to the speaker and the echo was saved as master volume. Now a per-device store (`AudioPreferences:CastDeviceVolumes`) restores the speaker's remembered level on connect; a new speaker keeps its own; the default is never pushed. The case-duplicated `audiopreferences:masterVolume` (75) is stale (written by the System Config page 2026-03-10) and never read. Owner check: set the speaker to 25 % on the speaker, reconnect → 25 %.** 🟠 **NEW 2026-09-29 (owner request) — reconnecting to a Cast device does not keep the volume; it comes back loud.** On every connect `SyncInitialVolumeAsync` adopts the SPEAKER's level as the console's master volume instead of restoring the console's; and the config store holds the master volume twice under case-different keys (`AudioPreferences:MasterVolume = 30`, `audiopreferences:masterVolume = 75`). — [detail](AUD-80.md)

### UI-15 — `isFirstRun` conflated "never seen a source" with "currently no source", so a `null → non-null` source change was not broadcast.

| Field | Value |
|---|---|
| Status | ✅ [#725](https://github.com/mmackelprang/RTest/pull/725) (squash `1bb8b34`, with `AUD-5` and `AUD-80`) — **verified by unit tests only.** The defect is unreachable on the box (33 of 33 logged startups restore a source before the first poll, and `ActiveSource` cannot return to `null`), so no UAT can observe the change and none was run. The owner's Cast-volume pass on the same PR does not exercise this code |
| Plan | _plan TBD — ⚠ **establish reachability on the box FIRST**: if `radio-api` always restores a source before the first poll, the startup case never fires and this row may close as "unreachable, documented". The fix itself is small (a separate `_hasObservedSource` sentinel so `null` can be an ordinary value) — ⛔ **do not "fix" it by broadcasting on the true first run**, that suppression is deliberate_ · likely auto-mergeable — no hardware, unit-testable, and `AudioStateUpdateServiceCacheOrderingTests` already carries the harness |
| Spec / handoff | _no spec doc — found by the `UI-13` pre-merge review (finding `L5`) and confirmed by code reading 2026-09-09_ · ⛔ **NOT caused by `UI-13` and not worsened by it** — identical in both orderings, which is why it was filed rather than folded in · ⭐ **Same family as `AUD-12` / `GV-12` / `UI-13`: state that stops tracking reality with nothing reporting a fault** — the `LogInformation` sits inside the same suppressed branch, so nothing logs either |
| Depends on | — _(no row dependency. ⚠ **Touches `CheckSourceChangedAsync`, which `UI-13` just rewrote** — rebase past it rather than re-deriving anchors, and **do not delete `TheFirstSourcePollEstablishesTheBaselineWithoutBroadcasting`**, which pins the genuine first run this row must not change. ⚠ **Two things the filer did NOT establish and must not be assumed**: whether `AudioManager._activeSource` can return to `null` after startup, and whether the missing broadcast is visible to the user who made the switch or only to other clients.)_ |
| Branch | `fix/ui-15-first-run-conflates-no-source` |

**Detail: [`queue/UI-15.md`](UI-15.md)**

✅🔬 **SHIPPED 2026-09-29: a separate `_hasObservedSource` flag marks the first poll, so "no source" after a first poll is no longer mistaken for "never seen". Unreachable on the box today (all 33 logged startups restore a source before the first poll) — fixed for correctness.** ⭐ **NEW 2026-09-09 — `isFirstRun` conflates "never seen a source" with "currently no source", so a real source change is silently NOT broadcast.** `CheckSourceChangedAsync` computes `isFirstRun` as `_lastActiveSourceType == null`, but `null` is also a legitimate observed value (`ActiveSource` is `IAudioSource?`), so **every `null → non-null` transition is suppressed as if it were the first poll**. — [detail](UI-15.md)

### AUD-29 — In Bluetooth mode the position bar never moved; the position now extrapolates between AVRCP events.

| Field | Value |
|---|---|
| Status | ✅ [#724](https://github.com/mmackelprang/RTest/pull/724) (squash `524b4f3`) — owner UAT 2026-09-30: *"BT position bar updates as expected."* Follow-up filed: `AUD-83` — with no phone connected the Bluetooth source reports `Playing` and its position counter runs (agent pre-pass 2026-09-29), possibly this row's extrapolation ticking with no device |
| Plan | _plan TBD — ⛔ **FIRST ESTABLISH WHETHER A MOVING BAR IS EVEN ACHIEVABLE OVER A2DP — do not assume it is.** Position would come from **AVRCP** (`org.bluez.MediaPlayer1`), and ⚠ **this repo has a documented history of reading the WRONG PROPERTY off that exact interface** — `AUD-17` is a row about a path that **has never executed**. ⛔ **If it is not achievable, the right fix may be to STOP SHOWING A POSITION BAR in BT mode** — a control that cannot work should not be displayed as though it can, which is the class this repo has spent the week removing. **"Hide it" is a legitimate outcome and must be priced against "make it work"** · ⚠ **Where does the stale `00:01:34.655` come from?** One-shot read, or **a leftover from a PREVIOUS SOURCE — which would be cross-source contamination and considerably more serious** · ⚠ **`duration` is null when the phone knows it** — AVRCP exposes it; if reachable and unread that is a smaller separable fix that alone makes `pct` renderable_ · ⛔ **NOT auto-mergeable** — user-visible surface, and the answer may be to remove a control |
| Spec / handoff | _no spec doc — ⭐ **THE EXACT INVERSE OF `AUD-24`, and the pair is instructive**: `AUD-24` = the clock advanced honestly while **seek did nothing**; this = **the clock is frozen** while audio plays. **Both tell the user something untrue about position; the failures are mirror images** · ⭐ **Assert the PRESENCE of advancement** — read `position` twice ≥3 s apart during confirmed playback and assert it **increased**. ⚠ **A test asserting `position != null` PASSES TODAY** — the value is non-null and wrong, which is the whole defect · ⛔ **Beware a vacuous run**: `AUD-10`'s degradation lets BT audio be **silently dead while state says `Playing`** — confirm `🔬 PipeWire OnProcess` is climbing **and** no `No audio data captured` warnings before trusting any position reading_ |
| Depends on | — _(no row dependency. ⚠ **Read `AUD-17` before touching AVRCP** — it is the precedent for reading the wrong property off `org.bluez.MediaPlayer1`. ⚠ **`AUD-10` can make any BT observation vacuous.**)_ |
| Branch | `fix/aud-29-bt-position-never-advances` |

**Detail: [`queue/AUD-29.md`](AUD-29.md)**

✅🔬 **SHIPPED 2026-09-29: duration was already read; Position now extrapolates from the last AVRCP position while Playing (capped at duration, frozen on pause, re-anchored on each AVRCP update). Owner UAT at the panel outstanding.** 🟠 **NEW 2026-09-10 — in BT mode the console's position bar NEVER MOVES and disagrees with the phone.** Owner: *"the bar on the console **doesn't move at all** in BT mode."* Measured twice, 3 s apart, audio playing: `pos=00:01:34.6550000 dur=None pct=None playing=True`. ⛔ **Position FROZEN at a stale NON-ZERO value; duration null; percentage null.** ⭐ **Not zero — something set it ONCE and nothing updated it since**, which points at a one-shot read rather than a missing feature. — [detail](AUD-29.md)

📝 **Note 2026-09-30 — no seek slider in Bluetooth mode, by design.** Owner question: *"I don't see a slider for BT - should there be one?"* No. BlueZ's `org.bluez.MediaPlayer1` exposes `Position` **read-only** and offers only `Play` / `Pause` / `Stop` / `Next` / `Previous` / `FastForward` / `Rewind` (the last two press-and-hold); AVRCP has no absolute seek, and the BT source reports `SupportsSeek: false` (`IsSeekable => false` at `BluetoothAudioSource.cs:231`, mapped at `AudioDtoMapper.cs:65`). A non-draggable position bar is the correct control. Optional future idea, **not filed**: hold-to-fast-forward / hold-to-rewind buttons driving `FastForward` / `Rewind`.

### UI-2 — Metrics leaves the top nav and becomes Settings → Diagnostics, without the fan-out (with `UI-4`, `UI-5`).

| Field | Value |
|---|---|
| Status | ✅ [#728](https://github.com/mmackelprang/RTest/pull/728) (squash `dffb55f`, with `UI-4` and `UI-5`, which had no queue rows of their own) — **agent-verified, not owner-run:** agent pre-pass 2026-09-29 ~22:47–22:57 EDT against the box ([`RETURN-CHECKLIST.md`](../uat/RETURN-CHECKLIST.md) evening batch §A): no Metrics pill; Diagnostics is the last Settings tab; tile → chart → close; a range change survived a reload; `/diagnostics` lands on the panel. Not done: the physical DevTray triple-tap. Minor findings recorded there, not filed: the chart's y-axis runs negative; the "Requests Api" tile always reads 0 (`api.requests.api` counts only bare `/api`) |
| Plan | _shipped; see the dossier_ |
| Spec / handoff | _`HANDOFF-GA-PUNCH-LIST.md` `UI-2`/`UI-4`/`UI-5`, D11, D13_ |
| Depends on | — |
| Branch | `feat/ui-2-diagnostics-under-settings` |

**Detail: [`queue/UI-2.md`](UI-2.md)**

✅🔬 **SHIPPED 2026-09-29 (with `UI-4`, `UI-5`; owner direction D11, D13) — Metrics leaves the top nav and becomes Settings → Diagnostics.** New `GET /api/metrics/window` (one SQL statement): open 44 → 3 requests, poll 41 → 1, ~480 SQL statements per poll → 1, every 15 s only while the tab shows. Per-tile sparklines trimmed (tap a tile for its chart); per-route API counters behind a toggle. `/diagnostics` opens the tab; `/metrics` and `/diagnostic` 404; DevTray "Fingerprint events" → `/diagnostics`. Owner UAT outstanding. — [detail](UI-2.md)

### UI-17 — The centre panel shows what each source needs.

| Field | Value |
|---|---|
| Status | ✅ [#715](https://github.com/mmackelprang/RTest/pull/715) (squash `52bf2ea`) + [#716](https://github.com/mmackelprang/RTest/pull/716) (squash `0a97f31`) — **agent-verified, not owner-run:** agent pre-pass 2026-09-29 ~22:47–22:57 EDT against the box ([`RETURN-CHECKLIST.md`](../uat/RETURN-CHECKLIST.md) evening batch §A): per-source default views; Bluetooth with nothing connected opens on CONNECT; the Queue pill on Radio shows the queue with no ⋮ and the radio keeps playing; the Stats chip is off by default and persists across a reload. Findings: the no-device Bluetooth `Playing` state is filed as `AUD-83`; History's top track "KFM/EBK (feat. Ca…" looks like an accumulated fingerprint misidentification (recorded, not filed) |
| Plan | _spec in the dossier; replaces the layout-level `RadioPanelToggleService` swap_ |
| Spec / handoff | _owner conversation 2026-09-29_ |
| Depends on | — |
| Branch | `feat/ui-17-centre-panel-per-source` |

**Detail: [`queue/UI-17.md`](UI-17.md)**

✅🔬 **SHIPPED 2026-09-29 as [#715](https://github.com/mmackelprang/RTest/pull/715) + [#716](https://github.com/mmackelprang/RTest/pull/716) (tuner header removed: the frequency well was squeezed under the meter); owner UAT at the panel outstanding.** 🟠 NEW 2026-09-29 (owner request, GA) — the centre panel shows what each source needs.** One tab strip for every source: File Player Queue·History (Queue first when it has tracks); Vinyl/USB/Test Tone History only; Radio opens on Radio controls, toggles to History; Bluetooth opens on Connect when nothing is connected, History when connected. Stats (Total Plays/Top Track/Top Artist) behind a chip, off by default, persisted. Queue tab File Player only; the Queue pill shows the queue whatever the source. — [detail](UI-17.md)

### AUD-13 — A USB source fell back to the first capture device; it now binds only to an input whose name contains its port, and refuses otherwise.

| Field | Value |
|---|---|
| Status | ✅ [#719](https://github.com/mmackelprang/RTest/pull/719) (squash `2006974`) — owner 2026-09-30 ([`RETURN-CHECKLIST.md`](../uat/RETURN-CHECKLIST.md) evening batch §A): Vinyl *"Vinyl sounds fine - even through casting."*; and *"AUD-13 is ok as is."* — the owner accepted as is that the unconfigured "USB Audio" source refuses silently (no Error state, no toast; the previous source keeps playing, because the refusal fires during source creation). No follow-up row |
| Plan | [`AUD-13-the-fallback-that-picks-the-first-jack.md`](../design/plans/AUD-13-the-fallback-that-picks-the-first-jack.md) · **0.5 d + two `curl`s** · ⛔ **NOT auto-mergeable** — it deliberately converts a working state into a failing one on a live appliance, and no gate can observe which jack made a sound · ⭐ **OWNER DECISION DISCHARGED 2026-09-08, and it dissolved the question rather than answering it.** ⚠ **The row's named defect is UNREACHABLE in production**: `USBPort: ""` never reaches `Contains("")` at `USBAudioSourceBase.cs:199` because `AudioSourceFactory.cs:158-162`/`:202-206` refuse a blank port, `RadioFactory.cs:336-339` returns false on one, and `SoundFlowDeviceManager.cs:250` throws `ArgumentException.ThrowIfNullOrEmpty` **22 lines earlier**. It read as true only because `USBAudioSourceTests.cs:58-59` **mocks the device manager away**, removing the backstop exactly where a reader watches the code run · ⚠ **The Radio half is do-nothing**: empty `Devices:Radio:USBPort` is correct, documented configuration — `SystemConfigPage.razor:280` already says *"Leave empty if using RTL-SDR"* · **The real defect is the same fallback reached by a NON-empty port** (`:207-214`): unmatched pattern → `captureDevices[0]`, ambiguous pattern → first match silently, zero devices → **system default** silently_ |
| Spec / handoff | _no spec doc — confirmed by code reading 2026-09-06 while planning `AUD-11`_ · `USBAudioSourceBase.cs:198-203` · `src/Radio.API/appsettings.json:51`/`:54` |
| Depends on | — _(no row dependency. **Touches `USBAudioSourceBase.cs`, shared by three sources.** Same area as `AUD-11`; neither blocks the other but expect anchors to move if both are in flight.)_ |
| Branch | — |

**Detail: [`queue/AUD-13.md`](AUD-13.md)**

✅🔬 **SHIPPED 2026-09-29 on `fix/aud-13-usb-port-refuses`: a USB source binds only to a physical input whose name contains its port; empty or unmatched refuses (Error + a Warning listing the inputs that exist). Owner rulings 2026-09-29: no-match also refuses; "USB Audio" stays unconfigured (it shows Error until a device is chosen). Owner check at the panel outstanding.** 🔬 **2026-09-30: merged as [#719](https://github.com/mmackelprang/RTest/pull/719) (squash `2006974`). Vinyl PASSED — owner: *"Vinyl sounds fine - even through casting."* USB Audio: the backend refuses correctly (agent pre-pass 2026-09-29: `no capture device matches USBPort "AB13X"`, then `Failed to create source: GenericUSB`), so it no longer plays the turntable — but the panel shows NO Error and no toast: the exception fires during source creation, so no source object exists to be in Error, and the previous source keeps playing. The configured port is `AB13X` (refused as no match), not empty. ⏳ Owner decision pending: accept as is, or surface the refusal (toast or an error state on the bubble).** ⭐ **NEW 2026-09-06 — `USBPort: ""` matches every device via `string.Contains("")`, so Radio, Vinyl and GenericUSB bind to whatever enumerates first, and the warning written to catch exactly this is unreachable.** — [detail](AUD-13.md)

### AUD-28 — The seek bar seeked on every drag frame, so scrubbing stuttered; it now seeks once, on release.

| Field | Value |
|---|---|
| Status | ✅ [#722](https://github.com/mmackelprang/RTest/pull/722) (squash `60e68bc`, with `UI-16`) — owner UAT 2026-09-30, by ear at the panel: *"AUD-28 Passes."* Agent pre-pass 2026-09-29 verified the single seek on release by API position (see the dossier) |
| Plan | _plan TBD **against the owner's ruling** — ⭐ **OWNER RULING 2026-09-25: SEEK-ON-RELEASE.** Commit the seek when the drag ends; **no debounce** (option 2 below is DECLINED). Accepted cost: **silence-then-jump, and scrub preview is lost.** The readout must still track the finger during the drag. See the dossier's 2026-09-25 section · ⛔ **A REGRESSION `AUD-24` INTRODUCED, and the row says so rather than softening it**: before that fix `SeekCoreAsync` assigned a field and returned, so dragging had **no audio effect and could not stutter**. The slider has **always** emitted continuously; nothing downstream ever acted on it. ⭐ **Same shape as `AUD-26`** — two rows in two days where repairing a dead mechanism exposed a live one. ⚠ **Do not read "new symptom after the fix" as "the fix was wrong"** · _(Superseded 2026-09-25 by the ruling above — kept for the reasoning:)_ ⛔ **THE OWNER'S PRESCRIPTION NAMES TWO DIFFERENT BEHAVIOURS AND A PLAN MUST CHOOSE EXPLICITLY**: (1) **commit on drag-END only** — silence then jump, ⭐ **removes scrub preview, which is a real feature**; (2) **debounce/throttle** — coarse scrubbing feedback retained. **Say which and why; do not silently pick the easier one** · ⚠ **Is the stutter the seeks, or the STOP/RESTART inside them?** ADR §14 Q3 licenses stop-and-restart-at-offset — **if each seek tears down and restarts the player, rate-limiting alone may not be enough. Measure first** · ⛔ **Do not fix a stutter by making the bar unresponsive** — if seeking defers to release, the READOUT must still track the finger, **which is how `AUD-24` started**_ · ⛔ **NOT auto-mergeable** — live audio path |
| Spec / handoff | _no spec doc — ⭐ **A unit test CAN pin the invariant even though the symptom is audible: COUNT ENGINE SEEK CALLS PER GESTURE.** Simulate a drag emitting N intermediate values and assert the engine received **1** (drag-end) or **≤ k** (throttled). ⚠ **That test must FAIL on `9ca42590`, where it receives N — say so and show it** · ⚠ **`RadzenSlider` may expose a change-on-release event**, in which case this is a one-line binding change with no debounce logic at all — **check before writing any** · ⚠ **`VoicemailPlayer` has NO drag handler** (established in `AUD-24`) so is likely unaffected — **confirm, do not assume** · ⭐ **Cabinet gate: drag SLOWLY and also FAST** — a debounce tuned on slow drags can still admit a burst on a quick one_ |
| Depends on | — _(no row dependency. **`AUD-24`** is the shipped parent — **its UAT PASSED; this is a follow-on, not a failure of it.** ⚠ **Sibling of `AUD-26`**, the other "a fix made a pre-existing defect observable" row.)_ |
| Branch | `fix/aud-28-seek-debounce-on-drag` |

**Detail: [`queue/AUD-28.md`](AUD-28.md)**

✅🔬 **SHIPPED 2026-09-29: a shared `SeekBar` sends exactly one seek on release (RadzenSlider 6.6.4 has no release event); the readout follows the finger while dragging; a tap still seeks. Owner UAT at the panel outstanding.** 🔬 **2026-09-30: merged as [#722](https://github.com/mmackelprang/RTest/pull/722) (squash `60e68bc`). Agent pre-pass 2026-09-29 ~22:47–22:57 EDT, verified by API position (console muted, not by ear): a slow 12-step drag left the position advancing normally, then ONE jump on release (to 65 %, where the finger stopped); a fast drag did not move it until release; a tap seeks; the readout followed the finger. Only the owner's by-ear check for stutter during a slow drag remains.** 🟠 **NEW 2026-09-10 — the seek bar seeks on EVERY drag frame, so scrubbing stutters.** Owner UAT: *"`AUD-24` works, but there are **lots of audio stutters when dragging**. We should not interrupt the currently playing stream until the drag completes and maybe 'debounces' for a few milliseconds."* ⭐ **`AUD-24` PASSED** — this is about what happens on the way there. — [detail](AUD-28.md)

### UI-16 — The voicemail progress bar could not be dragged and was hard to hit; it is now the shared `SeekBar`, seeking on release.

| Field | Value |
|---|---|
| Status | ✅ [#722](https://github.com/mmackelprang/RTest/pull/722) (squash `60e68bc`, with `AUD-28`) — owner UAT 2026-09-30, the touch check: *"UI-16 passes."* Agent pre-pass 2026-09-29 verified one re-anchor on release (see the dossier). Unblocks `PHN-2` U5 |
| Plan | _plan TBD — pointer events with seek-on-release (the `AUD-28` ruling for the file player applies by analogy: no debounce, commit when the drag ends), a touch target of at least ~44 px tall around the visible bar, and a visible thumb while dragging_ |
| Spec / handoff | _no spec doc — owner UAT 2026-09-28, [result](../uat/2026-09-28-phase1-console-checks/RESULT.md) check 1.6_ |
| Depends on | — _(unblocks `PHN-2` U5)_ |
| Branch | `fix/ui-16-voicemail-scrubber-drag` |

**Detail: [`queue/UI-16.md`](UI-16.md)**

✅🔬 **SHIPPED 2026-09-29 with `AUD-28`: the voicemail scrubber is the same `SeekBar` — drag and tap seek on release, 48 px touch target, thumb grows while dragging. Owner UAT (`PHN-2` U5) outstanding.** 🔬 **2026-09-30: merged as [#722](https://github.com/mmackelprang/RTest/pull/722) (squash `60e68bc`). Agent pre-pass 2026-09-29 ~22:47–22:57 EDT on an already-read voicemail: the server's playback anchor (`broadcastAtUtc`) did not change during a six-step drag and was re-anchored exactly once on release (to 77 %, where the finger stopped); the label tracked the finger; a tap seeks. Only the owner's touch check — is the bar easy to grab with a finger — remains.** 🟠 **NEW 2026-09-28 — the voicemail progress bar cannot be dragged and is hard to hit, so `PHN-2` U5 (voicemail + seek) still cannot be run.** Owner at the cabinet: *"the progress bar on voicemails either doesn't allow dragging or is hard to grab. I wasn't able to test that."* Both halves are true of `VoicemailPlayer.razor`: `.vm-scrubber` binds `@onclick` only (`:71`, `OnScrubberClickAsync`) — no pointer-down/move/up, so a drag does nothing — and its visible target is the thin dock progress bar. — [detail](UI-16.md)

### AUD-74 — Ducking could "end" during a new attack, restoring full volume mid-duck; duck episodes are now numbered.

| Field | Value |
|---|---|
| Status | ✅ [#723](https://github.com/mmackelprang/RTest/pull/723) (squash `866e333`) — owner UAT 2026-09-30, by ear: *"AUD-74 passes."* Agent pre-pass 2026-09-29 verified the duck held continuously across two announcements (see the dossier) |
| Plan | _plan TBD — suppress the ended event for a cancelled release, or sequence-number duck episodes; test with `FakeTimeProvider` (house idiom)_ |
| Spec / handoff | _no spec doc — found 2026-09-28 during Phase 2b_ |
| Depends on | — |
| Branch | `fix/aud-74-duck-release-race` |

**Detail: [`queue/AUD-74.md`](AUD-74.md)**

✅🔬 **SHIPPED 2026-09-29: duck episodes are numbered; a release superseded mid-fade still reports its source left but with `IsDucking: true`, so full volume is not restored mid-attack. Owner check: two announcements close together no longer swell in between.** 🔬 **2026-09-30: merged as [#723](https://github.com/mmackelprang/RTest/pull/723) (squash `866e333`). Agent pre-pass 2026-09-29 ~22:47–22:57 EDT (console muted): two announcements 1.5 s apart, `duckingState` polled every ~150 ms — ducked to 20 % and held continuously through both (active events 1 → 2 → 1), ramping back only after the last ended; both returned `completed`. Only the owner's by-ear check remains: no swell, and both heard in full (the duck began releasing ~0.45 s before announcement one's request returned — relevant to `AUD-73`).** 🟡 **NEW 2026-09-28 (code read, AUD-26 reviewer) — ducking can "end" during a new attack, so full volume returns while the new duck is still ramping down.** When `StartDuckingAsync` cancels a release that is still fading, that release's `StopDuckingAsync` still raises ducking-ended; `AudioManager` then restores full volume mid-attack. Predates AUD-26. — [detail](AUD-74.md)

### AUD-84 — A Cast speaker that dropped mid-stream crashed `radio-api`; the console now notices the loss and falls back to the local speakers.

| Field | Value |
|---|---|
| Status | ✅ [#736](https://github.com/mmackelprang/RTest/pull/736) (squash `646be99`, branch `fix/aud-84-cast-heartbeat-crash`) — the branch build `079d46c` was deployed for UAT; after the merge, `main` `646be99` was deployed 2026-09-30 and verified on both services (`Verified: API/Web is running commit 646be99`, `Kiosk is live`). Owner UAT at the console 2026-09-30 on `079d46c`, unplugging the Office speaker (Google Home Mini) while casting: *"powered up speaker again - audio started playing on console after disconnection."* then *"Re-picked Cast, it's playing on the office speaker again"* |
| Plan | _plan TBD at filing — the Builder chose the mechanism (below)_ · ⛔ **NOT auto-mergeable** — live audio path; owner re-test with the speaker: unplug while casting, `systemctl show radio-api -p NRestarts` unchanged |
| Spec / handoff | _no spec doc — [`RETURN-CHECKLIST.md`](../uat/RETURN-CHECKLIST.md) § Casting baseline 2026-09-30. Related punch-list row: **`AUD-37`** (`HANDOFF-GA-PUNCH-LIST.md` §4.2) — its "notice and fall back" core is addressed by this PR; auto-reconnect and the HttpMp3 stalled-write gap remain there_ |
| Depends on | — _(no row dependency. Same client-lifetime code as `AUD-37` and `AUD-54`; `AUD-81` touches the same file)_ |
| Branch | `fix/aud-84-cast-heartbeat-crash` |

**Detail: [`queue/AUD-84.md`](AUD-84.md)**

✅ **SHIPPED AND OWNER-VERIFIED 2026-09-30.** **The fix (from the Builder's report):** SharpCaster 3.0.0's `HeartbeatChannel.TimerElapsed` is an `async void` `System.Timers.Timer` handler, so a Broken-pipe `IOException` from its PING write escaped to the thread pool and aborted the process. New `src/Radio.Infrastructure/Audio/Outputs/SharpCasterCallbackGuard.cs` installs a `SynchronizationContext` that captures and reports exceptions from SharpCaster's `async void` callbacks — the heartbeat timer via its public `SynchronizingObject`, the PONG/CLOSE handlers via overriding subclasses — re-applied on every connect, and re-arms SharpCaster's one-shot heartbeat timer so its timeout can fire against a silent peer. `GoogleCastOutput` treats a guard fault, SharpCaster `Disconnected`, or DirectChannel send failures (10 consecutive, or one send stalled > 5 s) as a lost connection — once per connection, only while `Streaming` (a loss seen during `StartAsync` is held and replayed) — → `State = Error`, `Disconnected(IsConnectionLost = true)`, stream stopped, client closed. `AudioEngineInitializationService` falls back to the default local device via `SoundFlowAudioEngine.SetActiveOutputIfCurrentAsync` (check-and-switch under one lock), which unmutes local and persists it; the API broadcasts `OutputChanged` and the UI chip follows. **Gates (Windows):** 46 warnings / 0 errors `--no-incremental`; all test projects green except **six** `SrcVariableResamplerTests` (`libsamplerate.so.0`, `TEST-5`); 16 mutation checks, each failing its test; the reviewer found 3 MEDIUM, then 2 MEDIUM on re-review, all fixed. ⚠ **For the coordinator: `CLAUDE.md`'s known-failing list says "four `SrcVariableResamplerTests`"; the Builder measured six on Windows.** Not edited here. **Box evidence (MEASURED, 2026-09-30 EDT, box on `079d46c`):** `17:31:42 WRN DirectCast: send of chunk seq 232 stalled for 5s — reporting the connection lost`, then `Cast: lost the connection to "Office speaker" ("DirectChannel audio sends kept failing") — Cast output stopped`, then `Cast connection to "Office speaker" was lost (...) — switching to local output "Soundbar" ("out:Built-in Audio Analog Stereo")`. Fallback ≈ 5 s after the unplug. `systemctl show radio-api -p NRestarts` stayed **0**; **zero** `Unhandled exception` lines since the deploy. **The owner's re-pick of Cast found `AUD-85`** (picking Cast erases the saved default Cast speaker — filed as its own row). **Deferred follow-ups, not filed as rows:** (a) **no auto-reconnect when the speaker returns** — `AUD-37`'s remaining half; (b) **HttpMp3 mode**: a write blocked on SharpCaster's send lock never times out (DirectChannel is covered by the stall detector) — also carried on `AUD-37`; (c) a Warning `No Chromecast device connected` is logged on teardown after a loss — noise; (d) a millisecond race in the fallback cannot distinguish "the Cast that was lost" from "Cast re-picked" — documented in code; (e) if the device the fallback picks is hidden by display settings, the output chip matches nothing; (f) **pre-existing:** SharpCaster's receive loop drops messages with an unknown `type` (and calls `Debugger.Break()`), so DirectChannel `pong` replies never reach `DirectCastAudioChannel` — relevant to `AUD-54`(2); (g) **pre-existing:** stale `MainLayout.razor` line citations (`:387`, `:388`, `:399`, `:484`, `:1415`) in docs and comments. 🔴 **NEW 2026-09-30 (MEASURED — owner's casting baseline at the console, box on `b64c8cd`) — P0, GA-blocking: a Cast speaker that drops mid-stream crashes `radio-api` (unhandled exception in SharpCaster's heartbeat timer), restarting the whole console.** Unplugging the Office speaker (DirectChannel) → 16:36:36 EDT `Unhandled exception. System.IO.IOException: … Broken pipe` from `Sharpcaster.Channels.HeartbeatChannel.TimerElapsed` → 16:36:41 `code=dumped, status=6/ABRT` → 16:36:51 systemd restart; `radio-web` restarted with it, and the phone dropped. — [detail](AUD-84.md)

### AUD-36 — `IdentificationIntervalSeconds` was a dead setting that the System Config UI still offered; removed end to end.

| Field | Value |
|---|---|
| Status | ✅ [#741](https://github.com/mmackelprang/RTest/pull/741) (squash `b2073bb`) — deployed and SHA-verified on both services 2026-09-30, kiosk live; agent-verified on the box (start-up line, Playwright on the System Config page); nothing left for the owner |
| Plan | _decided in the PR: remove, not give it a meaning_ |
| Spec / handoff | _no spec doc — from `AUD-35`'s review_ |
| Depends on | — |
| Branch | `fix/aud-36-remove-identification-interval` |

**Detail: [`queue/AUD-36.md`](AUD-36.md)**

✅ **SHIPPED AND AGENT-VERIFIED 2026-09-30.** The setting was removed from the options class, the Web DTO, the System Config field, appsettings and the design docs. The start-up line now reports sample duration and idle poll. The appliance's stored `fingerprinting:identificationIntervalSeconds` row stays as an orphan, and it is harmless: a mutation-checked test pins the Web load against the box's real section JSON, and the deployed page loads the stored values with no interval field.

### AUD-16 — The deprecated RF320 USB radio and its submodule are removed; the RTL-SDR is the only tuner.

| Field | Value |
|---|---|
| Status | ✅ [#743](https://github.com/mmackelprang/RTest/pull/743) (squash `a4bad7c`) — owner instruction 2026-09-30: *"merge and deploy AUD-16"*. Rebased onto `16cf71b`; gates re-run on `929f953` (46 warnings / 0 errors `--no-incremental`; full suite green except the six known `SrcVariableResamplerTests` and the live-network NWS integration test). Deployed `a4bad7c` 2026-09-30 ~21:51 EDT, verified on both services, kiosk live. **Agent-verified on the box, not owner-run**: `/api/radio/devices` lists only `RTLSDRCore`; the RF320 field and dropdown option are gone (Playwright, 1920×720, zero console errors); four sources switched; SDR restored on 92.3 FM. Follow-up checks: `NRestarts=0` on `a4bad7c`, measured by batch D before its own deploy of `45a220e`; then, by the coordinator 2026-09-30 ~22:2x EDT on `45a220e`, USB Audio refused (HTTP 500, active source stayed Radio) and SDR retune to 100.1 and back (200/200). Nothing left for the owner |
| Plan | _decided by the owner ruling (D-D, remove)_ · _(superseded, kept for the record:)_ _plan TBD — ⚠ **"keep it, documented" is an acceptable close**; the greenfield rule makes removal permitted, not required. Scope first: is the `RaddyRF320BT/` submodule in or out, and what happens to an orphaned SQLite store row?_ |
| Spec / handoff | _no spec doc — owner input 2026-09-07: "The Radio USB connection has been deprecated so that the SDRRTL radio is really the only one supported"_ · **already live** at `RadioFactory.cs:147` (defaults to `RTLSDRCore`), `:336-339` (blank port ⇒ RF320 never offered), `SystemConfigPage.razor:280` (ships the copy) |
| Depends on | — _(no row dependency. **Not `AUD-13`** — that row's real defect is the wrong-jack fallback on a NON-empty port and must not be folded in.)_ |
| Branch | `fix/aud-16-remove-rf320` _(the row had named `chore/aud-16-retire-usb-radio-path`, which was never created)_ |

**Detail: [`queue/AUD-16.md`](AUD-16.md)**

✅ **SHIPPED AND AGENT-VERIFIED 2026-10-01.** Merged as [#743](https://github.com/mmackelprang/RTest/pull/743) (squash `a4bad7c`) and deployed 2026-09-30 ~21:51 EDT (2026-10-01 UTC). On the box, `GET /api/radio/devices` returns one device, `RTLSDRCore`. The System Config Devices tab shows only the Vinyl field, and the Radio tab dropdown lists only RTL-SDR. Vinyl, File Player, Bluetooth and Radio each switched. After the restart the SDR came back on 92.3 FM (signal 100) from the persisted `CurrentSource=Radio`, and the start-up warnings say nothing about Radio config. The three checks first recorded as not run are now covered. `NRestarts=0` on `a4bad7c` was measured by batch D before its own deploy of `45a220e`, so `a4bad7c` ran without a restart. The coordinator ran the other two 2026-09-30 ~22:2x EDT on `45a220e` (which contains `a4bad7c`). `POST /api/sources {GenericUSB}` returned HTTP 500 `no capture device matches USBPort 'AB13X'` and the active source stayed Radio, as accepted under `AUD-13`. `POST /api/radio/frequency` to 100100000 returned 200 with signal 100, and back to 92300000 returned 200 with signal 98. ⛔ **Corrected 2026-10-01:** the dossier had attributed two interleaved source switches (21:52:29 → Radio, 21:52:35 → FilePlayer) to a concurrent Builder. Batch D made no box changes before 22:03. The switches came through `POST /api/sources` with no client attribution in the log, so they are unattributed, most likely the owner at the panel. See the dossier. ✅🔬 **BUILT 2026-09-30 (Phase 2i): the RF320 USB radio is removed.** That covers `RadioAudioSource`, the factory branch, `DeviceOptions.Radio` and its DTOs, the System Config field and dropdown option, the `SourceTypeHelper` arms, the `external/RaddyRF320BT` submodule and `.gitmodules`, and CI's `submodules: true`. `AudioSourceType.Radio` is kept, now meaning the RTL-SDR. The box's orphaned `devices:radio` / `devices:Radio` rows and `Devices:Radio:USBPort=AB13X` are left in place. Mutation-checked tests show they are inert. ⛔ **Not deployed or box-verified.** The Builder's deploy was refused by the session's permission classifier. The post-deploy checks are listed in the dossier. Filed `AUD-89` from the review. 📝 **OWNER RULING 2026-09-28 (D-D, [`HANDOFF-GA-CLOSEOUT.md`](../handoffs/HANDOFF-GA-CLOSEOUT.md) §4): REMOVE ALL RaddyRF320BT SUPPORT — the USB radio source, its protocol/config/docs surface AND the `external/RaddyRF320BT` submodule. The RTL-SDR supersedes it. This is now a removal PR, not a keep-or-delete question; `"keep it, documented"` is no longer an acceptable close.** ⭐ **NEW 2026-09-08 — retire the deprecated USB radio path. ⚠ The deprecation itself is ALREADY implemented, so this is a removal decision, not a fix.** — [detail](AUD-16.md)

### UI-23 — Drag the preset bar with a finger; it already worked, closed with no code.

| Field | Value |
|---|---|
| Status | ✅ closed, no code change — 2026-10-01. Owner, re-testing on the box running `f77049b` (the `UI-21` build, no `UI-23` code): *"Drag presets works."* The build was dropped by the coordinator: a scripted drag path would only add gesture-conflict risk. |
| Plan | _none — closed before a plan_ |
| Spec / handoff | _owner, `UI-20` UAT check 2: "passes, but I'd like to be able to "drag" the bar in addition to pressing the arrow keys"_ |
| Depends on | `UI-20` |
| Branch | — _(investigated on `feat/ui-23-24-preset-bar-drag-osk`, which ships `UI-24` and `UI-27`)_ |

**Detail: [`queue/UI-23.md`](UI-23.md)**

✅ **CLOSED, NO CODE, 2026-10-01.** The strip is a native horizontal scroller (`overflow-x: auto`, mandatory scroll-snap, `touch-action: pan-x`). Driven in Chromium with trusted input, touch drags scroll it and snap; only a mouse-type pointer cannot drag it, and nothing in the tap or long-press paths swallows a touch drag. Why the owner's first attempt seemed not to work is not established; the dossier names the one read-only probe to run if it recurs.

### UI-22 — Signal strength had no colour on the BAND map; the bars now ramp grey → blue → cyan → green by dB above the map median.

| Field | Value |
|---|---|
| Status | ✅ [#756](https://github.com/mmackelprang/RTest/pull/756) (squash `f30ed06`) — owner, after a look at the panel on the SHA-verified branch build `3747802`: *"UI-22 approved."* Thresholds kept at 12/20 dB; the owner accepted 92.3 showing "weak" (blue). After the last of the 2026-10-01 merges the box's tree is byte-identical to `main` `4d483ff` (it reports `6ab5b74`), so no redeploy was needed |
| Plan | ✅ **MERGED #756 (`f30ed06`), owner-approved 2026-10-01.** Tiers in `FmBandMath.SignalTiers`; **12/20 kept** after counting the box's four stored maps (FM 74 grey / 17 blue / 8 cyan / 2 green; 92.3 is blue at 10.1 dB — see the dossier). Not archived yet. |
| Spec / handoff | [spec](../design-handoffs/2026-10-01-radio-presets-bar-and-band-colour.md) §5, Owner decisions Q5–Q6 |
| Depends on | — |
| Branch | `feat/ui-22-band-map-signal-colour` |

**Detail: [`queue/UI-22.md`](UI-22.md)**

✅ **SHIPPED AND OWNER-APPROVED 2026-10-01.** Merged as [#756](https://github.com/mmackelprang/RTest/pull/756) (squash `f30ed06`). The branch build `3747802` was deployed to `radio` and SHA-verified for the owner's look before merge. Owner: *"UI-22 approved."* The tiers live in `FmBandMath.SignalTiers`, and **12/20 dB were kept** after counting the box's four stored maps (FM 74 grey / 17 blue / 8 cyan / 2 green); the owner accepted 92.3 showing "weak"/blue at 10.1 dB. Spec PR 3 of [`2026-10-01-radio-presets-bar-and-band-colour.md`](../design-handoffs/2026-10-01-radio-presets-bar-and-band-colour.md). 🟢 **NEW 2026-10-01 (owner request) — colour the BAND map's bars by signal strength.** Owner: *"It also seems like the scan area could be color coded based on signal strength."* Cool ramp (owner decision): grey noise < 6 dB → blue 6–12 → cyan 12–20 → green ≥ 20 dB above the map median. The fill under the bars goes neutral grey; a small legend as page text in the status line; no extra mark for preset stations; colour-blind safe because height still encodes strength. ⚠ **12/20 dB are provisional** — verify against a real map on the box. Independent of `UI-20`; may ship first. — [detail](UI-22.md)

### UI-20 — The presets rail took 210 px and the band buttons wrapped; a preset bar now runs along the bottom of the radio panel and the six bands sit on one row.

| Field | Value |
|---|---|
| Status | ✅ [#757](https://github.com/mmackelprang/RTest/pull/757) (squash `0af90f4`) — owner panel UAT 2026-10-01 on the SHA-verified branch build `3ff9cd5`: *"1 - passed. 2- passes, but I'd like to be able to "drag" the bar in addition to pressing the arrow keys. 3 - passes. 4 - passes. 5 - passes, but the keyboard occludes the dialog. 6 - passes. 7 - passes."* The two follow-ups became `UI-23` (closed, drag already works) and `UI-24`. No redeploy needed after merge: the box's tree is byte-identical to `main` `4d483ff` |
| Plan | _built 2026-10-01 to the spec + owner decisions Q1–Q3; fit measured on the box first — no fallback needed ([dossier](UI-20.md))_ |
| Spec / handoff | [spec](../design-handoffs/2026-10-01-radio-presets-bar-and-band-colour.md) §2–§4, §7, §8, Owner decisions Q1–Q3 |
| Depends on | — |
| Branch | `feat/ui-20-preset-bar` |

**Detail: [`queue/UI-20.md`](UI-20.md)**

✅ **SHIPPED AND OWNER-VERIFIED 2026-10-01.** Merged as [#757](https://github.com/mmackelprang/RTest/pull/757) (squash `0af90f4`). The branch build `3ff9cd5` was deployed to `radio` and SHA-verified for the owner's panel UAT before merge. Owner: *"1 - passed. 2- passes, but I'd like to be able to "drag" the bar in addition to pressing the arrow keys. 3 - passes. 4 - passes. 5 - passes, but the keyboard occludes the dialog. 6 - passes. 7 - passes."* The two follow-ups became [`UI-23`](UI-23.md) (closed with no code: drag already works) and [`UI-24`](UI-24.md) (shipped in #761). On the hidden `＋ SAVE` card while tuned to a preset, the owner: *"The behavior is fine. I had forgotten that I was tuned to a preset."* ⚠ A test-only race fix went in before merge: `ab7575a4` makes `PresetBarModuleLoadTests.RenderDuringTheImport_DoesNotLoseTheFirstPlacement` rendezvous on the module's "reveal" call instead of on a render that never comes; it had failed under full-suite load. No production change. Spec PR 1. 🟡 **NEW 2026-10-01 (owner request, GA-nice) — a preset bar along the bottom of the radio panel, and all six band buttons on one row.** Owner: *"I'd like to consider moving the preset column to a bar across the bottom of the radio with touchable arrow pushbuttons to scroll left and right. … hopefully providing enough horizontal space for all band buttons on one row …"* The 210 px rail goes; ◀/▶ 58×60 paging arrows (page step, hold-to-repeat, swipe-snap); four ~129×60 cards (name up to two lines, `06 · FM 92.30`); auto-scroll to the playing preset except within 10 s of a manual scroll; an amber dot on the arrow when the playing preset is off-screen; a tappable `＋ SAVE` empty-slot card (owner decision, reversing the long-press-only save); long-press a card for rename/delete (no `⋮`); six ~102×56 band buttons in one row. ⚠ **The vertical budget leaves ~9 px — measure on the box before building**; fallback: AGC on the tune/scan row (~66 px freed). ⚠ **Fixes a pre-existing clip:** during a tuner scan the SCANNING row (`RadioControlPanel.razor:156-171`, needs 36 px with 16 free) pushes the AGC row off the bottom; the text moves into the signal-meter header. — [detail](UI-20.md)

### UI-21 — The preset bar did not follow the PRESETS knob; it now mirrors the knob's highlight while the knob's list is open.

| Field | Value |
|---|---|
| Status | ✅ [#758](https://github.com/mmackelprang/RTest/pull/758) (squash `7d2124e`) — owner panel UAT 2026-10-01 with the knob on the SHA-verified branch build `f77049b`: *"UI-21 knob checks all pass, merge it"*. No redeploy needed after merge: the box's tree is byte-identical to `main` `4d483ff` |
| Plan | _built 2026-10-01 to spec §4.8 — 46/0, suite green bar the known set, 12/12 mutants killed, review + polish fixed ([dossier](UI-21.md))_ |
| Spec / handoff | [spec](../design-handoffs/2026-10-01-radio-presets-bar-and-band-colour.md) §4.8 |
| Depends on | `UI-20` |
| Branch | `feat/ui-21-preset-bar-knob-mirror` |

**Detail: [`queue/UI-21.md`](UI-21.md)**

✅ **SHIPPED AND OWNER-VERIFIED 2026-10-01.** Merged as [#758](https://github.com/mmackelprang/RTest/pull/758) (squash `7d2124e`). The branch build `f77049b` was deployed to `radio` and SHA-verified for the owner's knob checks before merge. Owner: *"UI-21 knob checks all pass, merge it"*. No API or hub change. Spec PR 2. 🟢 **NEW 2026-10-01 — the preset bar mirrors the PRESETS knob's highlight while the knob's list is open.** The highlighted card scrolls into view with the overlay's highlight treatment, and clears when the overlay closes. ✅ **Data path confirmed by the Builder, no API/hub change:** the bar is a second subscriber to the Web's `EncoderHudService` singleton, which already carries every row and `HighlightIndex`; it matches by preset id (`preset:{id}` is now a documented wire contract). — [detail](UI-21.md)

### UI-25 — The DevTray was pinned to the top-right corner and its actions looked like readings; it now opens under the tap and marks what is tappable.

| Field | Value |
|---|---|
| Status | ✅ [#760](https://github.com/mmackelprang/RTest/pull/760) (squash `e8183e8`, with `UI-26`) — owner panel UAT 2026-10-01 on the SHA-verified branch build `d0b2e42`: *"This all looks good."* (read by the coordinator as the DevTray checks passing; the same message reported the CLIP shift still visible, which was `UI-27`, not yet deployed). No redeploy needed after merge: the box's tree is byte-identical to `main` `4d483ff` |
| Plan | _built 2026-10-01 from the owner's report; no Planner pass ([dossier](UI-25.md))_ |
| Spec / handoff | owner report (dossier) |
| Depends on | — |
| Branch | `fix/ui-25-26-devtray` |

**Detail: [`queue/UI-25.md`](UI-25.md)**

✅ **SHIPPED AND OWNER-VERIFIED 2026-10-01** with [`UI-26`](UI-26.md). Merged as [#760](https://github.com/mmackelprang/RTest/pull/760) (squash `e8183e8`). The branch build `d0b2e42` was deployed to `radio` and SHA-verified for the owner's panel UAT before merge. Owner: *"This all looks good."* ⚠ The coordinator read this as the DevTray checks passing; the same message reported the CLIP shift still visible, which was `UI-27`, not yet deployed at the time. 🟡 **NEW 2026-10-01 (owner report at the panel) — the DevTray opens under the tap, and its actions look like actions.** Owner: *"For the debug tray - it should appear under the area pressed. … This dialog should clearly show which areas are \"actionable\" by a highlight or some other method."* The tray was pinned to the top-right corner while the triple-tap slot sits left of Home (#711). Now `dev-gesture.js` passes the third tap's x and the slot's edges; `DevTrayPlacement` hangs the tray just below the slot centred on the tap, clamps it 12 px inside the viewport and flips above when there is no room; a tap outside closes it. Actions are raised, accent-bordered buttons with an icon, a hint and a pressed state (≥ 64 px); the two read-only readings are a flat strip, not buttons; the × is a 56 px target. ⚠ There is still one 64 px gesture slot, so "under the area pressed" moves the tray by up to ~64 px. — [detail](UI-25.md)

### UI-26 — "Dump audio frame" stranded the kiosk on an error page it could not leave; both DevTray file cards now fetch server-side and report in the card.

| Field | Value |
|---|---|
| Status | ✅ [#760](https://github.com/mmackelprang/RTest/pull/760) (squash `e8183e8`, with `UI-25`) — owner panel UAT 2026-10-01 on the SHA-verified branch build `d0b2e42`: *"This all looks good."* (read by the coordinator as the DevTray checks passing). No redeploy needed after merge: the box's tree is byte-identical to `main` `4d483ff` |
| Plan | _built 2026-10-01 from the owner's report; no Planner pass ([dossier](UI-26.md))_ |
| Spec / handoff | owner report (dossier) |
| Depends on | — |
| Branch | `fix/ui-25-26-devtray` |

**Detail: [`queue/UI-26.md`](UI-26.md)**

✅ **SHIPPED AND OWNER-VERIFIED 2026-10-01** with [`UI-25`](UI-25.md). Merged as [#760](https://github.com/mmackelprang/RTest/pull/760) (squash `e8183e8`). The branch build `d0b2e42` was deployed to `radio` and SHA-verified for the owner's panel UAT before merge. Owner: *"This all looks good."* (the coordinator's reading: the DevTray checks passed). "Dump Audio Frame" and "Download logs" no longer navigate away. ⚠ **The dump endpoint itself is still a 501 stub** (`AudioDebugController`): no audio-frame dump feature exists yet, and the card now says so in place. 🟠 **NEW 2026-10-01 (owner report at the panel; kiosk trap) — "Dump audio frame" left the kiosk on an error page it could not leave.** Owner: *"'Dump Audio Frame' brings up an error message in a new browser page that you can't get out of on the touchscreen. This is a perma-fail situation without restarting the web ui."* Root cause: the card `window.open()`ed `<ApiBaseUrl>/api/audio/debug/dump-frame`, which is a **deliberate 501 stub** (`AudioDebugController`), so Chrome rendered its JSON in a window with no back button. "Download logs" had the same shape (a 404 or an unreachable API would strand it too). Both are now fetched server-side; the outcome is written into the card (`501 · Audio-frame dump not yet implemented`), and a success is saved in-page from a blob — no navigation. No other stranding path exists in `src/Radio.Web`. The API is unchanged. — [detail](UI-26.md)

### UI-24 — Text-entry dialogs were centred under the in-app keyboard; they now hang from the top, clear of it.

| Field | Value |
|---|---|
| Status | ✅ [#761](https://github.com/mmackelprang/RTest/pull/761) (squash `4d483ff`, with `UI-27`) — owner panel UAT 2026-10-01 on the SHA-verified branch build `6ab5b74`: *"These all pass"*. The box reports `6ab5b74`, and its tree is byte-identical to `main` `4d483ff` (verified by `git diff`), so no redeploy was needed |
| Plan | _built 2026-10-01 — shared top-anchored overlay/card (§20a) on the panel's three and the Radio page's two; Radzen dialogs with text fields (Save Playlist, file browser ×2) via `KioskEntryDialog.CssClass`, raised above the top bar; a source guard for future call sites; 46/0, 17/17 mutants killed ([dossier](UI-24.md))_ |
| Spec / handoff | — |
| Depends on | — |
| Branch | `feat/ui-23-24-preset-bar-drag-osk` |

**Detail: [`queue/UI-24.md`](UI-24.md)**

✅ **SHIPPED AND OWNER-VERIFIED 2026-10-01** with [`UI-27`](UI-27.md). Merged as [#761](https://github.com/mmackelprang/RTest/pull/761) (squash `4d483ff`). The branch build `6ab5b74` was deployed to `radio` and SHA-verified for the owner's panel UAT before merge. Owner: *"These all pass"*. Filed from `UI-20` UAT check 5; the same PR closed [`UI-23`](UI-23.md) with no code. 🟡 **NEW 2026-10-01 (owner, `UI-20` UAT check 5: *"the keyboard occludes the dialog"*) — text-entry dialogs are hidden by the on-screen keyboard.** It is the in-app keyboard (`virtual-keyboard.js`; GNOME's never opens for Chrome here), fixed to the bottom with its top edge at y = 348 and not resizing the page. Every dialog holding a text field was centred, putting field and buttons under it. Pre-existing since #373. — [detail](UI-24.md)

### UI-27 — The CLIP pill moved the radio panel 3 px each time it appeared; it is now always rendered, out of flow.

| Field | Value |
|---|---|
| Status | ✅ [#761](https://github.com/mmackelprang/RTest/pull/761) (squash `4d483ff`, with `UI-24`) — owner panel UAT 2026-10-01 on the SHA-verified branch build `6ab5b74`: *"These all pass"*. The box reports `6ab5b74`, and its tree is byte-identical to `main` `4d483ff` (verified by `git diff`), so no redeploy was needed |
| Plan | _built 2026-10-01 — pill always rendered, out of flow, shown by `.is-on`; zero rect change across CLIP × scan chip; 7/7 mutants killed ([dossier](UI-27.md))_ |
| Spec / handoff | — |
| Depends on | — |
| Branch | `feat/ui-23-24-preset-bar-drag-osk` |

**Detail: [`queue/UI-27.md`](UI-27.md)**

✅ **SHIPPED AND OWNER-VERIFIED 2026-10-01** with [`UI-24`](UI-24.md). Merged as [#761](https://github.com/mmackelprang/RTest/pull/761) (squash `4d483ff`). The branch build `6ab5b74` was deployed to `radio` and SHA-verified for the owner's panel UAT before merge. Owner: *"These all pass"*. ⚠ The cause predated `UI-20`: the pill had been inserted on demand since #367. 🟡 **NEW 2026-10-01 (owner: *"when the `CLIP` tag appears above the signal strength bar, it causes the whole screen to "shift" by a couple of pixels"*) — the CLIP pill moves the radio panel.** Inserted on demand, the 19.5 px pill made the 16.5 px RSSI header 3 px taller and everything below moved (measured live; since #367, not `UI-20`). — [detail](UI-27.md)

### AUD-77 — BT album art was lost across a track change; closed by owner validation with no code (the cause of the fix is inferred, not established).

| Field | Value |
|---|---|
| Status | ✅ closed, no code change — owner validation 2026-10-02: *"#3 - I validated this yesterday - it passes."* Likely fixed by `AUD-14` (#726, `b64c8cd`) — an inference, see below |
| Plan | _owner script in the dossier: reproduce with `Radio.Infrastructure.Audio` + `…Platform.Bluetooth` at Debug (`LOG-5`), then the `Bluetooth playback status:` lines plus a raw `dbus-monitor` capture decide between three causes (no AVRCP `Playing` edge, an unknown status mapped to `Stopped`, or the bit cleared). Fix only after that_ _(never run — closed first)_ |
| Spec / handoff | _no spec doc — found 2026-09-29_ |
| Depends on | `AUD-33` |
| Branch | `fix/aud-77-bt-art-straddled-sample` _(docs only: the investigation, no code)_ |

**Detail: [`queue/AUD-77.md`](AUD-77.md)**

✅ **CLOSED BY OWNER VALIDATION 2026-10-02, NO CODE.** Owner: *"#3 - I validated this yesterday - it passes."* Nothing was built for this row; the investigation below is the whole of the work. ⚠ **INFERENCE, not established:** the likely reason it passes now is `AUD-14` ([#726](https://github.com/mmackelprang/RTest/pull/726), squash `b64c8cd`, merged and deployed 2026-09-30). It fixed a stale AVRCP watcher that survived a player re-attach, which can leave the BT source stuck in `Ready` with no `Playing` edge — the mechanism this row's investigation found (the source sat in `Ready` for the whole of "APT."). Supporting, not proving: the 2026-09-29 observation ran on `24b6ce7`, an `AUD-15` branch build that does not have `b64c8cd` in its history. No phone session, `dbus-monitor` capture or Debug-level log read was done to confirm it, so which of the dossier's causes (a)/(b)/(c) it was is still unknown. 🟡 **INVESTIGATED 2026-09-30, NOT BUILT — held for a phone session.** The missing re-identification is **not** in the fingerprint pipeline: the 2026-09-29 file sink shows the BT source sat in **`Ready` from 15:58:10 to 16:00:51** while "APT." played, and the identification loop only samples a `Playing` source. The one sample taken was correctly dropped as pre-track (`AUD-33`). A sibling of `AUD-12`'s stall. _Filed 2026-09-29 as "BT album art is lost when the recognition sample straddles a track change"._ — [detail](AUD-77.md)

### AUD-85 — Picking Cast erased the saved default Cast speaker; the one-tap pick now connects once and a failed connect never clears the default.

| Field | Value |
|---|---|
| Status | ✅ [#764](https://github.com/mmackelprang/RTest/pull/764) — merged 2026-10-02 on the owner's instruction, *"#2 - retry the push/merge. I'll do the commands if I have to."* `origin/main` with `AUD-37` (#751) was merged into the branch first. Squash `8df918b`, deployed to `radio` 2026-10-02 and SHA-verified on both services (`/api/health/version` `8df918b` on `:5000` and `:5002`, kiosk live). **Owner check at the console 2026-10-02: *"AUD-85 passed."*** (picking Cast connects without opening the dropdown, and the saved default survives). ⚠ **The agent box UAT was NOT run** — the merge step was interrupted by a permission refusal and the owner resolved the `ROADMAP` conflict himself; the owner's check is the validation of record ([dossier](AUD-85.md) § Deploy and owner check) |
| Plan | _plan TBD — make exactly one party connect (the API's auto-connect **or** the UI's explicit connect), and/or have the UI treat "already connecting / connected to the same device" as success rather than clearing the default; the plan decides_ · ⛔ **NOT auto-mergeable** — output-selection path; owner Cast-pick check at the console (pick Cast, then read the default back from the config store) |
| Spec / handoff | _no spec doc — [`RETURN-CHECKLIST.md`](../uat/RETURN-CHECKLIST.md) § Casting baseline, `AUD-84` re-test. Related punch-list row: **`AUD-54`** (`HANDOFF-GA-PUNCH-LIST.md` §5), whose 2026-09-30 evidence ① is the same race at 16:39:12_ |
| Depends on | — _(no row dependency. Follow-up to `AUD-84` ([#736](https://github.com/mmackelprang/RTest/pull/736)), archived. Same Cast lifecycle family as `AUD-54`)_ |
| Branch | `fix/aud-85-cast-pick-clears-default` |

**Detail: [`queue/AUD-85.md`](AUD-85.md)**

✅ **SHIPPED AND OWNER-VERIFIED 2026-10-02.** Merged as [#764](https://github.com/mmackelprang/RTest/pull/764) (squash `8df918b`) on the owner's instruction: *"#2 - retry the push/merge. I'll do the commands if I have to."* Deployed to `radio` the same day and SHA-verified on both services. Owner, at the console: *"AUD-85 passed."* The agent box UAT was not run. **As built:** the one-tap pick sends only `POST /api/devices/cast/connect`, so one party connects. A failed connect never clears the saved default. The dropdown shows the connected device. A failed pick restores the output the server reports. `cast/connect` answers 200 when it is already streaming to the same device, 409 while the output is mid-transition, and 502 (restoring local) when Cast is not live after the output gate. A failed device switch while casting restores local. It keeps `AUD-37`'s rule that `cast/connect` cancels the reconnect watcher first, made pick-aware in review: `CancelCastReconnectForCastPickAsync` waits up to 15 s for a running reconnect; a pick of the same device keeps the watcher's connection, another device cancels it, and an expired budget answers 409 touching nothing; the watcher's tear-down is atomic with the output gate (`TearDownCastOutputUnlessActiveAsync`). "Stop casting" still clears the default deliberately (existing behaviour, see the dossier). 🟠 **NEW 2026-09-30 (MEASURED — found during the `AUD-84` owner UAT, box on `079d46c`) — picking Cast erases the saved default Cast speaker: the UI's connect races the API's own auto-connect, gets a 500, and clears the default.** At 17:32:55 EDT the output switch to `google-cast` started the API's background auto-connect to "Office speaker"; 5 ms later the UI's own `POST /api/devices/cast/connect` failed `Cannot connect in state Connecting` (500), and the UI, reading any failure as "device not reachable", deleted the default (`Saved default Cast device:  ()`). The API's auto-connect then succeeded at 17:32:59 — so Cast plays, but `AudioPreferences:DefaultCastDeviceId` is now `''` and the console cannot restore Cast after a restart. — [detail](AUD-85.md)

### UI-31 — the band map view gets a strip under the plot, preset carets, a Discover button, and a RADIO tab

| Field | Value |
|---|---|
| Status | ✅ [#767](https://github.com/mmackelprang/RTest/pull/767) — owner panel UAT passed 2026-10-02 (*"UI-31 passes."*), merged as `b3aeda7`; the box ran the identical tree (`c52ec3d`) for the UAT, so no redeploy |
| Plan | [`2026-10-02-band-view-strip.md`](../design-handoffs/2026-10-02-band-view-strip.md) |
| Spec / handoff | _owner report, 2026-10-02_ |
| Depends on | `UI-29` ✅ ([#765](https://github.com/mmackelprang/RTest/pull/765)) _(touches `AUD-76` / `AUD-91` / `UI-22` BAND behaviour)_ |
| Branch | `feat/ui-31-band-strip-discover` |

**Detail: [`queue/UI-31.md`](UI-31.md)**

✅ **SHIPPED 2026-10-02.** Owner: *"UI-31 passes."* The RADIO tab (stored value still `Band`), the 91 px strip (band name and range, discovery status and colour key, help text, Discover), the in-canvas axis with preset carets, and the canvas-sizing fix. Follow-ups noted in the PR: API/RTLSDRCore sentences still say "scan", and the SW reason quotes 2.3–26.1 MHz against the pill's 1.6–30.

### OPS-14 — the API docs (OpenAPI + Scalar) are served on the box, and the DevTray says where

| Field | Value |
|---|---|
| Status | ✅ shipped 2026-10-02 on the owner's choice of option 1 (see the dossier); PR and squash SHA recorded in the next banner |
| Plan | — |
| Spec / handoff | — |
| Depends on | — |
| Branch | `ops/ops-14-api-docs-on-box` |

**Detail: [`queue/OPS-14.md`](OPS-14.md)**

✅ **SHIPPED 2026-10-02.** `/openapi/v1.json` and the Scalar UI at `/scalar/v1` were mapped only in Development, so the box answered 404 for both; they are now mapped in every environment. The DevTray shows the address as plain text, never a link (owner: *"don't actually open them on the console though"*).

### AUD-97 — after a restart the panel showed the Soundbar as the output while the saved Cast device played

| Field | Value |
|---|---|
| Status | ✅🔬 shipped 2026-10-02 by the coordinator; owner check on the panel outstanding (PR and SHA in the next banner) |
| Plan | — |
| Spec / handoff | — |
| Depends on | — |
| Branch | `fix/aud-97-output-display-after-restart` |

**Detail: [`queue/AUD-97.md`](AUD-97.md)**

✅🔬 **SHIPPED 2026-10-02, owner check outstanding.** Page load took the current output from `/api/devices/output/default`, which answers the hardware default sink whatever is playing; it now reads the output list's `IsActive` entry.

### UI-28 — Shuffle / Repeat switch themselves off while a file plays (server-side: the values lived only in a reloadable options cache)

| Field | Value |
|---|---|
| Status | ✅ [#765](https://github.com/mmackelprang/RTest/pull/765) — owner panel UAT passed (*"PR#765 passes."*), merged as `e955f63` |
| Plan | _no plan — owner-reported defect; root cause in the dossier_ |
| Spec / handoff | _owner report, 2026-10-02_ |
| Depends on | — |
| Branch | `fix/ui-28-29-shuffle-band-tab` |

**Detail: [`queue/UI-28.md`](UI-28.md)**

✅ **SHIPPED 2026-10-02.** Owner: *"PR#765 passes."* Shuffle and Repeat no longer reset when the progress bar updates (the toggles survive config reloads; the store holds one key per case variant).

### UI-29 — the BAND visualizer tab moves to the end of the picker and is selectable only while the Radio is the active source

| Field | Value |
|---|---|
| Status | ✅ [#765](https://github.com/mmackelprang/RTest/pull/765) — owner panel UAT passed (*"PR#765 passes."*), merged as `e955f63` |
| Plan | _no plan — owner request; the fallback rule is in the dossier_ |
| Spec / handoff | _owner report, 2026-10-02_ |
| Depends on | — _(touches `AUD-76` / `AUD-91` / `UI-22` BAND behaviour)_ |
| Branch | `fix/ui-28-29-shuffle-band-tab` |

**Detail: [`queue/UI-29.md`](UI-29.md)**

✅ **SHIPPED 2026-10-02.** Owner: *"PR#765 passes."* The BAND (now RADIO) visualizer tab is last in the picker and selectable only while Radio is the active source.

### UI-30 — a disconnected visualizer shows a disconnected icon and label in the visualization area; the header dot is removed

| Field | Value |
|---|---|
| Status | ✅ [#765](https://github.com/mmackelprang/RTest/pull/765) — owner panel UAT passed (*"PR#765 passes."*), merged as `e955f63` |
| Plan | _no plan — owner ruling; behaviour in the dossier_ |
| Spec / handoff | _owner ruling, 2026-10-02_ |
| Depends on | — |
| Branch | `fix/ui-28-29-shuffle-band-tab` |

**Detail: [`queue/UI-30.md`](UI-30.md)**

✅ **SHIPPED 2026-10-02.** Owner: *"PR#765 passes."* A disconnected visualizer shows a disconnected icon in the plot area instead of a small green dot on the tab.

### UI-32 — the file player's queue actions are on screen (no ⋮ menu), and Add folder queues a folder's tracks with an Include subfolders option

| Field | Value |
|---|---|
| Status | ✅ [#769](https://github.com/mmackelprang/RTest/pull/769) — owner panel UAT passed (*"UI-32 + UI-34 both pass."*), merged 2026-10-02 (squash SHA in the next banner) |
| Plan | _no plan — owner request; behaviour and the designer consult in the dossier_ |
| Spec / handoff | _owner request, 2026-10-02_ |
| Depends on | — _(related: `UI-17`, which put the ⋮ there; `AUD-75`, the allowed-directory set)_ |
| Branch | `feat/ui-32-file-player-actions` |

**Detail: [`queue/UI-32.md`](UI-32.md)**

✅ **SHIPPED 2026-10-02.** Owner: *"UI-32 + UI-34 both pass."* The file player's queue actions are on-screen buttons (no ⋮ menu), Clear queue asks first, and Add folder adds a folder with an Include subfolders switch through the new `GET /api/files/folder-tracks` (real-path guards, 500-track cap, 20 s timeout).

### UI-34 — Save Playlist's Playlist Name and Description fields no longer run past the dialog's right edge

| Field | Value |
|---|---|
| Status | ✅ [#769](https://github.com/mmackelprang/RTest/pull/769) — owner panel UAT passed (*"UI-32 + UI-34 both pass."*), merged 2026-10-02 (squash SHA in the next banner) |
| Plan | _no plan — owner-reported defect; measurements in the dossier_ |
| Spec / handoff | _owner report, 2026-10-02_ |
| Depends on | — _(related: `UI-24`, which top-anchored the dialog)_ |
| Branch | `feat/ui-32-file-player-actions` |

**Detail: [`queue/UI-34.md`](UI-34.md)**

✅ **SHIPPED 2026-10-02.** Owner: *"UI-32 + UI-34 both pass."* Save Playlist's fields stay inside the dialog (a 400 px form `min-width` in a 400 px dialog removed; a scan test forbids inline pixel `min-width` in dialogs).

### AUD-96 — queue rows were re-read from the NAS on every request, and the 500 ms poller did it continuously

| Field | Value |
|---|---|
| Status | ✅ [#771](https://github.com/mmackelprang/RTest/pull/771) — owner panel UAT passed 2026-10-02 (*"UAT - these all pass"*) on the combined test build `552396d`; merged as `46df8b5` |
| Plan | _no plan — owner-reported, measured on the box; design in the dossier_ |
| Spec / handoff | _owner report, 2026-10-02_ |
| Depends on | — |
| Branch | `perf/aud-96-ui-35-snappy-switch` |

**Detail: [`queue/AUD-96.md`](AUD-96.md)**

✅ **SHIPPED 2026-10-02.** Owner: *"UAT - these all pass"* Measured on the box (File Player playing, 10 s windows): WiFi rx 120 MB → 0.05 MB, CIFS reads 1,010 → 0, `GET /api/queue/full` 2.36 s → 0.012–0.027 s.

### UI-35 — a source switch waited on the queue before the centre panel and the source pill changed

| Field | Value |
|---|---|
| Status | ✅ [#771](https://github.com/mmackelprang/RTest/pull/771) — owner panel UAT passed 2026-10-02 (*"UAT - these all pass"*) on the combined test build `552396d`; merged as `46df8b5` |
| Plan | _no plan — owner-reported; root cause in the dossier_ |
| Spec / handoff | _owner report, 2026-10-02_ |
| Depends on | — |
| Branch | `perf/aud-96-ui-35-snappy-switch` |

**Detail: [`queue/UI-35.md`](UI-35.md)**

✅ **SHIPPED 2026-10-02.** Owner: *"UAT - these all pass"* Measured on the box (File Player playing, 10 s windows): WiFi rx 120 MB → 0.05 MB, CIFS reads 1,010 → 0, `GET /api/queue/full` 2.36 s → 0.012–0.027 s.

### ENC-23 — hold the SLEEP pill 600 ms for deep sleep: Standby AND the panel powered off at once, through `ENC-22`'s `PanelPowerService.PowerOffNow` (works with the timer off; refused, panel left on, without a connected stable encoder); a VOLUME press lights it and wakes to the full UI, consumed (no mute toggle). Fill from 300 ms, SCREEN OFF at 600 ms, fires on lift

| Field | Value |
|---|---|
| Status | ✅ [#772](https://github.com/mmackelprang/RTest/pull/772) — owner panel UAT passed 2026-10-02 (*"UAT - these all pass"*) on the combined test build `552396d`; merged 2026-10-02 (squash SHA in the next banner) |
| Plan | _no plan — owner request; behaviour and decisions in the dossier_ · ⛔ **NOT auto-mergeable** — owner panel UAT with the knob (dossier § Owner checks) |
| Spec / handoff | _owner request, 2026-10-02_ · [`ENC-22`](ENC-22.md) |
| Depends on | `ENC-22` ✅ |
| Branch | `feat/enc-23-24-sleep-gestures` |

**Detail: [`queue/ENC-23.md`](ENC-23.md)**

✅ **SHIPPED 2026-10-02.** Owner: *"UAT - these all pass"* — follow-ups filed from the same UAT: `UI-36` (visualizations pause ~15 s after a deep sleep) and `ENC-25` (a VOLUME turn in normal sleep should wake the console).

### ENC-24 — VOLUME long-press → Standby and short-press-on-release (mute) ALREADY EXISTED (unchanged feel); new: a turn while held cancels the hold once it nets ≥ 2 detents (one stray detent does not), and a late threshold callback cannot fire into a newer press

| Field | Value |
|---|---|
| Status | ✅ [#772](https://github.com/mmackelprang/RTest/pull/772) — owner panel UAT passed 2026-10-02 (*"UAT - these all pass"*) on the combined test build `552396d`; merged 2026-10-02 (squash SHA in the next banner) |
| Plan | _no plan — owner request; behaviour in the dossier_ · ⛔ **NOT auto-mergeable** — owner panel UAT with the knob |
| Spec / handoff | _owner request, 2026-10-02_ · [encoder handoff §4](../design-handoffs/HANDOFF-rotary-encoder-mapping.md) |
| Depends on | — |
| Branch | `feat/enc-23-24-sleep-gestures` |

**Detail: [`queue/ENC-24.md`](ENC-24.md)**

✅ **SHIPPED 2026-10-02.** Owner: *"UAT - these all pass"* — follow-ups filed from the same UAT: `UI-36` (visualizations pause ~15 s after a deep sleep) and `ENC-25` (a VOLUME turn in normal sleep should wake the console).

### AUD-98 — a File Player list lost the tracks it had played at every restart, so Repeat All repeated only the remainder

| Field | Value |
|---|---|
| Status | ✅ [#773](https://github.com/mmackelprang/RTest/pull/773) — owner panel UAT passed 2026-10-02; merged as `24fcf62` |
| Plan | _no plan — owner-reported, measured on the box; design in the dossier_ |
| Spec / handoff | _owner question, 2026-10-02_ |
| Depends on | — |
| Branch | `fix/aud-98-queue-keeps-played` |

**Detail: [`queue/AUD-98.md`](AUD-98.md)**

✅ **SHIPPED 2026-10-02.** Owner: *"Remaining items all pass."* (wrap, Save as playlist, ✕) and *"All of these items pass."* on `7583e06`. Restart measured on the box: 25 tracks before and after, same order and states, the 4 played tracks restored as played (Shuffle on, Repeat All).

### UI-36 — visualizations sometimes paused for ~15 s after waking from deep sleep

| Field | Value |
|---|---|
| Status | ✅ [#774](https://github.com/mmackelprang/RTest/pull/774) — owner panel UAT passed 2026-10-02; merged 2026-10-02 (squash SHA in the next banner) |
| Plan | _no plan — owner report; built directly_ |
| Spec / handoff | _owner report 2026-10-02_ |
| Depends on | — _(related: `UI-33`, `ENC-23`)_ |
| Branch | `fix/ui-36-enc-25-wake` |

**Detail: [`queue/UI-36.md`](UI-36.md)**

✅ **SHIPPED 2026-10-02.** Owner: *"All of these items pass."* on `7583e06`. ⚠ **The cause was not proven** — the fix guards three plausible mechanisms (live handlers attached before start-up reads, a latest-wins draw loop, a 2 s stall re-subscribe) and adds `UI-36` log lines that say which side stalled if it recurs; the pause was intermittent, so one passing session is weak evidence. Re-open on any recurrence with those log lines.

### ENC-25 — turning VOLUME in normal sleep (Standby) wakes the console and changes the volume

| Field | Value |
|---|---|
| Status | ✅ [#774](https://github.com/mmackelprang/RTest/pull/774) — owner panel UAT passed 2026-10-02; merged 2026-10-02 (squash SHA in the next banner) |
| Plan | _no plan — owner report; built directly_ |
| Spec / handoff | _owner report 2026-10-02_ |
| Depends on | — _(related: `ENC-6` D22, `ENC-23`, `ENC-24`)_ |
| Branch | `fix/ui-36-enc-25-wake` |

**Detail: [`queue/ENC-25.md`](ENC-25.md)**

✅ **SHIPPED 2026-10-02.** Owner: *"All of these items pass."* on `7583e06` — after a first round that ran on `1daecde` (without this fix) and failed exactly as reported, a pre-fix baseline. Owner also noted: *"pressing sleep currently always mutes.  I'm ok with that behavior."*

### AUD-87 — owner ruling on overlapping announcements: keep the mixing; the phone announces at 9; a hang-up stops only the phone's announcement

| Field | Value |
|---|---|
| Status | ✅ owner ruling 2026-10-02 built; merged by the PR that archived this row (PR number and squash SHA in the next banner) |
| Plan | _no plan — decision row; built directly from the ruling_ |
| Spec / handoff | _owner ruling 2026-10-02:_ *"#1 - a:keep, b:move to priority 9, c:hangup should only affect the phone announcement."* |
| Depends on | `AUD-73` ([#739](https://github.com/mmackelprang/RTest/pull/739)) |
| Branch | `fix/aud-87-phone-priority-scoped-stop` |

**Detail: [`queue/AUD-87.md`](AUD-87.md)**

✅ **RULED AND BUILT 2026-10-02.** (a) a lower-priority announcement keeps mixing — no change. (b) `PhoneIntegration:AnnouncementPriority` defaults to **9**, above the notification default 8, so a doorbell no longer cuts off the caller's name. (c) each ringing call's announcement runs under its own token; a hang-up cancels that token instead of calling the stop-all `StopAsync`, so a doorbell playing alongside keeps playing. ⚠ **`radio`'s SQLite config store holds `phoneintegration:announcementPriority = 8` and `phoneintegration:enabled = true`** (read-only, 2026-10-02): the box keeps 8 until the owner changes that row, and phone integration is connected to the RotaryPhone hub there. ⚠ The box may never announce a call at all: its logs show only `Idle` call states, consistent with a suspected `CallStateChanged(phoneId, state)` vs `(state, phoneNumber)` contract mismatch — see the dossier; unfiled, predates this row. Not deployed.

### GV-10 — Confirm-or-close: do conversation bubbles render the list snippet instead of the full body? Closed by owner ruling with no code (falsified as a Radio Console defect).

| Field | Value |
|---|---|
| Status | ✅ closed, no code change — owner ruling 2026-10-02: *"#2 - close."* |
| Plan | _no plan — the "investigate first" instruction was discharged 2026-09-06_ |
| Spec / handoff | [F-5 diagnosis 2026-09-06 — FALSIFIED as a Radio Console defect](../uat/2026-07-31-gv-live-data/F-5-DIAGNOSIS.md) · [UAT F-5](../uat/2026-07-31-gv-live-data/REPORT.md) |
| Depends on | `GV-3` |
| Branch | — _(closed on `fix/aud-87-phone-priority-scoped-stop`, docs only)_ |

**Detail: [`queue/GV-10.md`](GV-10.md)**

✅ **CLOSED BY OWNER RULING 2026-10-02, NO CODE.** Owner: *"#2 - close."* Bubbles bind `SmsMessageDto.Text` verbatim, with no data or CSS truncation; the bubble and the list preview matched because both come from the same wire slot, not because the bubble renders a snippet. **Cross-repo:** whether Google's `SmsTextIdx` carries a full body or a snippet is a RotaryPhone question; nothing was filed there by this closure.

### PHN-11 — an incoming call shows a large banner overlay with the caller; it closes on a touch, an answer or the call ending, and Ignore waits on RotaryPhone

| Field | Value |
|---|---|
| Status | ✅ [#777](https://github.com/mmackelprang/RTest/pull/777) — owner panel UAT passed 2026-10-02; merged 2026-10-02 (squash SHA in the next banner) |
| Plan | _no plan — owner request built directly; design spec at right_ · ⛔ **NOT auto-mergeable — HELD for owner panel UAT** (a real call to the rotary phone) |
| Spec / handoff | [`design-handoffs/2026-10-02-incoming-call-banner.md`](../design-handoffs/2026-10-02-incoming-call-banner.md) |
| Depends on | — _(Ignore needs a RotaryPhone decline endpoint; see the dossier)_ |
| Branch | `feat/phn-11-incoming-call-banner` |

**Detail: [`queue/PHN-11.md`](PHN-11.md)**

✅ **SHIPPED 2026-10-02.** Owner: *"For 777 all pased."* on `6efb4df` (a real call to the rotary phone, checks 1–7). Owner rulings recorded in the dossier: Ambient knobs while the banner is up and the lit panel after a deep-sleep call accepted; **no console Answer control, ever**; the Phone page's Reject becomes **Ignore** when RotaryPhone ships the decline route (`design/FUTURE-WORK.md`). Ignore is built and disabled behind `RotaryPhone:DeclineSupported` until then; the request is in RotaryPhone's lane with a boundary-doc Change Log row.

### PHN-12 — the API's phone client misread RotaryPhone's hub contract, so no call was ever announced on the box

| Field | Value |
|---|---|
| Status | ✅ [#777](https://github.com/mmackelprang/RTest/pull/777) — owner panel UAT passed 2026-10-02; merged 2026-10-02 (squash SHA in the next banner) |
| Plan | _no plan — contract fix, built in `PHN-11`'s PR_ · ⛔ **NOT auto-mergeable — HELD for owner panel UAT with `PHN-11`** (a real call is announced) |
| Spec / handoff | _the RotaryPhone source (`SignalRNotifierService.OnStateChanged`), cited in the dossier_ |
| Depends on | — _(ships with `PHN-11`; merged `AUD-87` first)_ |
| Branch | `feat/phn-11-incoming-call-banner` |

**Detail: [`queue/PHN-12.md`](PHN-12.md)**

✅ **SHIPPED 2026-10-02.** Owner: *"For 777 all pased."* — the same call now produced the console's first-ever call announcement. `PhoneCallClient` binds `CallStateChanged(phoneId, state)` and `IncomingCall(phoneId, number)` in RotaryPhone's order, pinned by a contract test over real SignalR.

### AUD-1 — Split `UseShazamForAllSources`: source metadata wins per field; fingerprinting only fills what is missing

| Field | Value |
|---|---|
| Status | ✅ [#667](https://github.com/mmackelprang/RTest/pull/667) (squash `e726f80`), deployed and SHA-verified — owner box UAT passed 4/4, 2026-09-26 (dossier § UAT). Archived 2026-10-04: the row had been ✅ in the live table since 2026-09-26. |
| Plan | ✅ **MERGED 2026-09-26 as `e726f80` ([PR #667](https://github.com/mmackelprang/RTest/pull/667)), deployed (SHA verified on both services), owner box UAT PASSED 4/4** — see the dossier § UAT. Follow-ups found during UAT: `AUD-32` (silent tag-read failure), `AUD-33` (stale identification applied across a track change). _History as built:_ **BUILT 2026-09-25 on `fix/split-shazam-fingerprint-vs-overwrite`.** Per-field precedence via `Radio.Core.Models.Audio.SourceMetadataPrecedence`, BT + FilePlayer; flag NOT renamed. ⚠ The plan missed `USBAudioSourceBase`'s own `TrackIdentified` overwrite (runs while Playing/Paused) — BT now overrides it. See the dossier's BUILT section · [`AUD-1-split-the-fingerprint-gate-from-the-overwrite.md`](../design/plans/AUD-1-split-the-fingerprint-gate-from-the-overwrite.md) · **0.75 d** (F1) / **0.5 d** (F2) · ⛔ **NOT auto-mergeable** — live audio path, user-visible metadata, UAT needs a phone · ✅ **UNBLOCKED BY OWNER DECISION 2026-09-08 — and the rule is simpler than the F1/F2 split.** *"When metadata is available from the audio source, use the source metadata (song name, album name, album art). When one or more is missing, use fingerprinting to augment the missing data."* **Precedence is per FIELD, not per track**, and the same rule applies to **both** sources — so FilePlayer follows BT (F1), but by making one rule true everywhere rather than by imitation. Keep the always-fingerprint gate at `:837`; ⛔ **CORRECTED 2026-09-08** — replace the overwrite at `:867-891` with per-field fill-if-missing. ⚠ **NOT "the behaviour already on the preserve branch at `:893-905`"**, as this cell previously said: that branch fills **cover art only** and never touches Title/Artist/Album, so an empty AVRCP title would end up with no title at all. The preserve path must GAIN per-field text fill — new behaviour, not behaviour made reachable. ⚠ Treat an empty string from the source as **missing**, not as an authoritative blank. ⚠ **`AUD-17` makes this self-correcting on Bluetooth** — AVRCP never supplies art there, so art is always "missing" and fingerprinting always fills it, which is exactly today's working ~99% · _Planner's prior recommendation, now superseded but its evidence still stands:_ `PlayHistory` shows **44 of 52 file plays had their tags overwritten**, two fabricated titles, a **U+2010 non-breaking hyphen** corrupting `blink‐182`, and nine competing cover-art hashes for a track whose embedded art has one. 79% of files carry embedded art and `:2126-2128` replaces it unconditionally · ⚠ **THE FLAG MUST NOT BE RENAMED.** The SQLite store outranks both JSON layers and already holds `fingerprinting:useShazamForAllSources\|true`; a rename orphans that row, the new key falls through to `appsettings.json`'s `false`, and **BT album art dies** — the one outcome this row forbids. Not theoretical: `fingerprinting:fpcalcPath` is already orphaned there from the AcoustID→SongRec rename · ⚠ Anchor drift: `appsettings.json:91` → **`:93`**_ |
| Spec / handoff | _no spec doc — the diagnosis is in this row_ · provenance: 2026-08-10 debugging session; PR #469 is the adjacent merged fix |
| Depends on | — _(no row dependency. **Touches the same file and method region as PR #469** (`BluetoothAudioSource.OnTrackIdentified`), which is merged — rebase, don't re-derive. **Also touches `FilePlayerAudioSource.cs`, which #468 changed on 2026-08-11** — the anchors above are already re-sited, but rebase rather than trusting any earlier copy.)_ |
| Branch | `fix/split-shazam-fingerprint-vs-overwrite` |

**Detail: [`queue/AUD-1.md`](AUD-1.md)**

**Split `UseShazamForAllSources` into the two independent decisions it currently conflates.** — [detail](AUD-1.md)

### AUD-17 — AVRCP album art never worked; the dead AVRCP cover-art read is removed and BT art comes from song recognition

| Field | Value |
|---|---|
| Status | ✅ [#742](https://github.com/mmackelprang/RTest/pull/742) (squash `a86349f`) — owner UAT passed 2026-10-04 (BT album art), reported by the coordinator. |
| Plan | ✅ **RULED 2026-09-30 — option A, a removal PR (≤ ½ d, Phase 2i):** delete the never-firing `ArtUrl`/`mpris:artUrl` read and `CacheAvrcpArtAsync`'s unreachable branch; fix the "MPRIS" comment and the `:339`/`:358` log strings; leave the SongRec art path alone. Scope and verification in the dossier's last section · _(superseded by the ruling, kept for the reasoning:)_ _plan TBD — ⚠ **the first question is whether to fix it at all.** `ImgHandle` is an OBEX BIP handle and **BlueZ 5.72 ships no BIP client**, so the options are implement BIP, **delete the dead path** (probably right — SongRec already supplies art on ~99% of rows), or upgrade BlueZ. Whatever is chosen, **fix the comment and the `:339`/`:358` log strings**, which claim MPRIS about a BlueZ interface_ · ⛔ **NOT auto-mergeable** if the path is changed rather than deleted — needs the owner's phone |
| Spec / handoff | _no spec doc — measured read-only on `radio` 2026-09-08: **`file://` is ZERO across all 45,210 `TrackMetadata` rows, every source**, and `PlayHistoryTracker.cs:733-737` writes any BT-supplied URL raw at row creation, so one would have appeared. Of 66 `Avrcp` rows with art, **26 share a content-addressed filename with a `Shazam` row** (`AlbumArtCacheService.cs:46`/`:80` hash the image bytes, so a shared name means byte-identical), 1 with `Manual`_ · ⛔ **Do NOT "correct" `queue/AUD-1.md:26` or `ROADMAP.md:133`** — their conclusion is right, only their mechanism is incomplete |
| Depends on | — _(no row dependency. ⚠ **`Source` records the TITLE's provenance, not the art's** — `UpdateRecentPlayHistoryCoverArtAsync` (`:1070-1112`) writes `CoverArtUrl` without touching `Source`, and its only live caller is the SongRec path. Any future row reasoning from `Source='Avrcp'` about **art** is reasoning from the wrong column.)_ |
| Branch | `fix/aud-17-remove-dead-avrcp-art` |

**Detail: [`queue/AUD-17.md`](AUD-17.md)**

⛔ **RETRACTED AND REWRITTEN 2026-09-08, the same night it was filed — AVRCP album art has NEVER worked, and this was never a regression.** `LinuxBluetoothService.cs:2761-2765` reads the MPRIS names `ArtUrl`/`mpris:artUrl` off a proxy on `org.bluez.MediaPlayer1`, which publishes **`ImgHandle`** — so `CacheAvrcpArtAsync` has never executed. 📝 **2026-09-30: owner reports *"Bluetooth album art passes."*** — the art arrives via song recognition (SongRec), not AVRCP, so it does not close this row. ✅ **OWNER RULING 2026-09-30: *"AUD-17 recommendation is fine."* — option A: close the dead AVRCP cover-art code path; art continues to come from song recognition. Buildable now as a small removal row, sequenced with Phase 2i (confirm-or-close).** ✅🔬 **SHIPPED 2026-09-30 (Phase 2i): the Linux `ArtUrl`/`mpris:artUrl` read is removed and the two "No MPRIS media player" warnings name `org.bluez.MediaPlayer1`. ⚠ `CacheAvrcpArtAsync` was NOT unreachable — the Windows media-session watcher and the mock service feed it, and `AUD-1`'s source-art tests run through it — so it is kept, renamed `CacheSourceSuppliedArtAsync`, and documented as never running on the appliance. Filed `AUD-88` for the Windows art it silently drops. Owner check left: BT album art still appears on a played track.** — [detail](AUD-17.md)

### AUD-26 — switching source during an active duck left the new source at full volume; a source registered during a duck now inherits it

| Field | Value |
|---|---|
| Status | ✅ [#694](https://github.com/mmackelprang/RTest/pull/694) (squash `0917ef2`) — owner by-ear UAT passed 2026-09-28. Archived 2026-10-04: the row had been ✅ in the live table since then. |
| Plan | ✅ **Owner by-ear UAT PASSED 2026-09-28** (switch during a duck, switch back, Next during a duck, normal notification). _plan TBD — ⚠ **the removal in `StopAsync` may be correct in isolation**; the defect may be the **ORDERING** against registration, not the removal · ⚠ **establish which switch paths are affected** — source switch is the observed one; check reconnect and error-recovery for the same read-after-remove ordering **before scoping the fix to one call site** · ⚠ **What SHOULD the new source's level be mid-duck is a DESIGN question, not a bug question** — inherit the current duck, or start un-ducked and be ducked on the next event. **Say which and why**_ · ⛔ **NOT auto-mergeable** — live audio path |
| Spec / handoff | _no spec doc — ⭐ **PRE-EXISTING, but `AUD-2` made it OBSERVABLE for the first time**: before `AUD-2` shipped, ducking did not work **at all**, so this defect was invisible behind a larger one. ⚠ **Expect this class after ANY fix that restores a broken mechanism — masked defects become reachable. Do NOT read "new symptom after `AUD-2`" as "`AUD-2` caused it"** · ⭐ **Assert the PRESENCE of attenuation on the newly-registered source** by reading back the registered component's `Volume`, as `AUD-2`'s tests do — ⛔ **an indexer write to a wrong key throws nothing and returns nothing**, so "did not throw" passes on a broken tree · ⚠ **Beware a vacuous test**: if the fixture ducks to `1.0` the assertion passes on the defect_ |
| Depends on | — _(no row dependency. **`AUD-2`** is the shipped parent — read its PR for the key-registration map, four `AudioSourceType`s across five concrete classes. ⚠ **`BluetoothAudioSource` derives from `USBAudioSourceBase` but overrides three methods without calling base** and shadows `_playbackId`, so "all USB sources behave alike" is false.)_ |
| Branch | `fix/aud-26-duck-lost-on-source-switch` |

**Detail: [`queue/AUD-26.md`](AUD-26.md)**

🟠 **NEW 2026-09-09 — switching source during an active duck leaves the new source at FULL VOLUME.** `AudioManager`'s source-switch path: `StopAsync` removes the entry from `_duckingMultipliers` **before registration reads it back**, so the incoming source registers with no multiplier. Found by `AUD-2`'s Builder while fixing the key mismatch. — [detail](AUD-26.md)

### AUD-32 — some MP3s' ID3 tags failed to load silently; tag reads fall back to TagLib

| Field | Value |
|---|---|
| Status | ✅ [#669](https://github.com/mmackelprang/RTest/pull/669) (squash `89a58c5`), deployed `f409bb9` — owner UAT passed at the cabinet 2026-09-28 (Phase 1 check 1.8). Archived 2026-10-04: the row said "ready to archive" since then. |
| Plan | ✅ **MERGED 2026-09-26 as [#669](https://github.com/mmackelprang/RTest/pull/669), deployed to `radio` 2026-09-28 (`f409bb9`) — ✅ **owner UAT PASSED at the cabinet 2026-09-28 (Phase 1 check 1.8) — ready to archive.** Built on `fix/aud-32-tag-read-fallback`.** Cause: SoundFlow 1.4.1 rejects ID3v2.2 tags wholesale (`CorruptFrameError`); TagLib reads them. New `AudioTagReader` (SoundFlow → TagLib fallback) behind all four tag-reading sites. See the dossier § BUILT |
| Spec / handoff | _no spec doc — measured on `radio` 2026-09-26_ |
| Depends on | — _(touches `FilePlayerAudioSource.UpdateMetadataFromFile`; AUD-1 merged)_ |
| Branch | — |

**Detail: [`queue/AUD-32.md`](AUD-32.md)**

🟠 **NEW 2026-09-26 — some MP3s' ID3 tags silently fail to load, so AUD-1 treats tagged fields as missing and fingerprinting fills them.** Seen in `AUD-1`'s UAT: `Hear What They Say.mp3` (tag `artist=Kevin MacLeod`) was shown as artist `Dsp Records North`; `Meditating Beat.mp3` (title/artist/album all tagged) was filled on all four fields. Both logged `Duration: 00:00:00`; `08-I'm Not In Love.mp3` loaded fine. — [detail](AUD-32.md)

### AUD-33 — a fingerprint result that arrived after a track change was applied to the new track

| Field | Value |
|---|---|
| Status | ✅ [#670](https://github.com/mmackelprang/RTest/pull/670) (squash `3cf14db`), deployed `f409bb9` — owner UAT passed at the cabinet 2026-09-28 (Phase 1 check 1.8). Archived 2026-10-04: the row said "ready to archive" since then. |
| Plan | ✅ **MERGED 2026-09-26 as [#670](https://github.com/mmackelprang/RTest/pull/670), deployed to `radio` 2026-09-28 (`f409bb9`) — ✅ **owner UAT PASSED at the cabinet 2026-09-28 (Phase 1 check 1.8) — ready to archive.** Built on `fix/aud-33-drop-stale-identifications`.** `TrackIdentifiedEventArgs.CaptureStartedAt`; FilePlayer and BT drop a result sampled before their current track started, and forget it from duplicate suppression so the new track is still identified. See the dossier § BUILT |
| Spec / handoff | _no spec doc — measured on `radio` 2026-09-26_ |
| Depends on | — _(pre-dates AUD-1; the old overwrite had it too. Same handler as `AUD-32`)_ |
| Branch | — |

**Detail: [`queue/AUD-33.md`](AUD-33.md)**

🟡 **NEW 2026-09-26 — a fingerprint result that arrives after a track change is applied to the NEW track.** 08:38:01 skip to `Meditating Beat.mp3`; 08:38:10 `Fingerprint result for file 'Here's to the Night' by 'Eve 6'` filled all four fields on it. The sample was captured from the previous track. — [detail](AUD-33.md)

### AUD-34 — a stale identification that crossed a source switch or BT reconnect was still applied

| Field | Value |
|---|---|
| Status | ✅ [#723](https://github.com/mmackelprang/RTest/pull/723) (squash `866e333`, with `AUD-74` and `AUD-78`) — owner UAT passed 2026-10-04, reported by the coordinator. |
| Plan | _plan TBD — stamp on source activation too_ |
| Spec / handoff | _no spec doc_ |
| Depends on | — _(follows `AUD-33`)_ |
| Branch | — |

**Detail: [`queue/AUD-34.md`](AUD-34.md)**

✅🔬 **SHIPPED 2026-09-29: `AudioManager.SwitchSourceAsync` stamps source activation; BT and File drop identifications sampled before the later of their track start and that activation.** 🟡 **NEW 2026-09-26 — a stale identification that crosses a SOURCE SWITCH or BT reconnect is still applied.** `AUD-33`'s track-start stamp only moves on a track-key / file-path change; neither is reset on deactivation. From `AUD-33`'s review (M2). — [detail](AUD-34.md)

### AUD-35 — the identification loop busy-spun a CPU core whenever there was nothing to identify

| Field | Value |
|---|---|
| Status | ✅ [#671](https://github.com/mmackelprang/RTest/pull/671) (squash `e46fa68`), deployed `f409bb9` — owner UAT passed at the cabinet 2026-09-28 (Phase 1 check 1.8). Archived 2026-10-04: the row said "ready to archive" since then. |
| Plan | ✅ **MERGED 2026-09-26 as [#671](https://github.com/mmackelprang/RTest/pull/671), deployed to `radio` 2026-09-28 (`f409bb9`) — ✅ **owner UAT PASSED at the cabinet 2026-09-28 (Phase 1 check 1.8) — ready to archive.** Built on `fix/aud-35-identification-loop-idle-wait`.** A cycle that captured nothing now waits `IdlePollIntervalMs` (1 s) on the token `RequestImmediateIdentification` cancels. Red test: 629,167 polls in 2 s. See the dossier § BUILT |
| Spec / handoff | _no spec doc — measured on `radio` 2026-09-26_ |
| Depends on | — |
| Branch | — |

**Detail: [`queue/AUD-35.md`](AUD-35.md)**

🔴 **NEW 2026-09-26 — the identification loop busy-spins a CPU core whenever there is nothing to identify.** Measured on `radio`: `Radio.API` 72 CPU-min in 75 wall-min, one thread-pool thread at 99.9 %, nothing playing. `ExecuteAsync` skips the idle wait when there are no failures, but an early-returning cycle never awaits. — [detail](AUD-35.md)

### AUD-73 — overlapping announcements are arbitrated instead of mixing

| Field | Value |
|---|---|
| Status | ✅ [#739](https://github.com/mmackelprang/RTest/pull/739) (squash `41311b5`) — agent UAT on the box (dossier); owner UAT passed 2026-10-04, reported by the coordinator. |
| Plan | ✅ **[#739](https://github.com/mmackelprang/RTest/pull/739)** — agent UAT on the box in the dossier; **owner by-ear check outstanding** (two announcements via the API: the first stops when the second starts, no swell between) |
| Spec / handoff | _no spec doc — found 2026-09-28 during Phase 2b_ |
| Depends on | — |
| Branch | `fix/aud-73-announcement-preempt` |

**Detail: [`queue/AUD-73.md`](AUD-73.md)**

✅🔬 **SHIPPED 2026-09-30 — overlapping announcements are arbitrated: higher priority replaces lower, the newer of two equal priorities replaces the older, a lower priority plays alongside (never cuts off).** Measured before the fix on the box: two announcements 1.5 s apart both returned `completed`, two events ducked at once; the owner's by-ear pass could not see it because **Send Test** stays disabled until its request returns. 🟡 _Filed 2026-09-28 (code read, 2b Builder) as "a second announcement does not stop the first; both play at once"._ — [detail](AUD-73.md)

### AUD-76 — a touchable FM band map ("BAND") replaces the "Fall" visualizer; "VU" is removed

| Field | Value |
|---|---|
| Status | ✅ [#745](https://github.com/mmackelprang/RTest/pull/745) (squash `6c33ec3`, PR 1) + [#746](https://github.com/mmackelprang/RTest/pull/746) (squash `16cf71b`, PR 2) — owner UAT passed 2026-10-04, reported by the coordinator. |
| Plan | _two PRs: sweep service + stored map + API ([#745](https://github.com/mmackelprang/RTest/pull/745)); then BAND view + touch-to-tune + Fall/VU removal (PR 2)_ |
| Spec / handoff | _owner conversation 2026-09-29_ |
| Depends on | — |
| Branch | `feat/aud-76-band-view` |

**Detail: [`queue/AUD-76.md`](AUD-76.md)**

✅🔬 **SHIPPED 2026-09-30 in two PRs; owner UAT outstanding — a touchable FM band map ("BAND") replaces the "Fall" visualizer; "VU" is removed.** PR 1 ([#745](https://github.com/mmackelprang/RTest/pull/745)): the channel sweep, stored map and `GET/POST /api/radio/bandmap`, silent on a timer while the dongle is idle, on request or while asleep when the radio plays. PR 2 (`feat/aud-76-band-view`): the BAND view, tap-to-tune (strongest peak within ±0.4 MHz, else nearest channel; switches to the radio first) and the Fall/VU removal. Owner checks: touch feel on the panel; by ear, a requested live scan is silent and the station returns cleanly. — [detail](AUD-76.md)

### AUD-78 — play history's in-flight entry is finalised at shutdown while the container is alive

| Field | Value |
|---|---|
| Status | ✅ [#723](https://github.com/mmackelprang/RTest/pull/723) (squash `866e333`, with `AUD-34` and `AUD-74`) — owner UAT passed 2026-10-04, reported by the coordinator. |
| Plan | _plan TBD — finalise from `IHostApplicationLifetime.ApplicationStopping` (or a hosted service's `StopAsync`) while the container is alive_ |
| Spec / handoff | _no spec doc — found 2026-09-29 in the file sink_ |
| Depends on | — |
| Branch | `fix/aud-78-history-finalize-on-stop` |

**Detail: [`queue/AUD-78.md`](AUD-78.md)**

✅🔬 **SHIPPED 2026-09-29: `PlayHistoryShutdownFinalizer` (hosted service) finalises the in-flight entry in `StopAsync` while the container is alive; `Dispose` only unsubscribes. Box check: the next deploy logs `Finalized in-flight play history entry … during shutdown` and no `Failed to finalize`.** 🟢 **NEW 2026-09-29 — `PlayHistoryTracker.Dispose()` cannot finalise the in-flight entry at shutdown: the service container is already disposed.** `ObjectDisposedException` from `CreateScope` (`PlayHistoryTracker.cs:880-895`), a Warning with stack trace on every `radio-api` stop (every deploy). Startup orphan cleanup is the documented backup, so no data should be lost. — [detail](AUD-78.md)

### AUD-81 — while casting, the console's volume and mute drive the Cast speaker

| Field | Value |
|---|---|
| Status | ✅ [#749](https://github.com/mmackelprang/RTest/pull/749) (squash `82f5840`) + [#750](https://github.com/mmackelprang/RTest/pull/750) (squash `590c40d`) — owner UAT passed 2026-10-04: the volume knob changes the Cast volume. |
| Plan | ✅ **[#749](https://github.com/mmackelprang/RTest/pull/749) + [#750](https://github.com/mmackelprang/RTest/pull/750)** — design as built and both box UATs in the dossier |
| Spec / handoff | _no spec doc — owner ruling 2026-09-30 ([`RETURN-CHECKLIST.md`](../uat/RETURN-CHECKLIST.md) evening batch §D)_ |
| Depends on | `AUD-80` ✅ ([#725](https://github.com/mmackelprang/RTest/pull/725)) |
| Branch | `feat/aud-81-console-drives-cast-volume` |

**Detail: [`queue/AUD-81.md`](AUD-81.md)**

✅🔬 **SHIPPED 2026-10-01 ([#749](https://github.com/mmackelprang/RTest/pull/749) + follow-up [#750](https://github.com/mmackelprang/RTest/pull/750), box on `590c40d`) — while casting, the console's volume and mute drive the Cast speaker.** ⚠ #749's box UAT found that a level change unmutes the Google Home Mini, so knob moves under a muted console unmuted it. #750 holds the level until the console unmutes. A silent re-UAT on `590c40d` passed: speaker muted through three moves, the held level applied on unmute, follow, mute, and the teardown unmute confirmed over a new connection. A per-connection curve, anchored at (console, speaker), means the first move never jumps; upward moves are capped at 3× the step. `SET_VOLUME` is coalesced, with a 3 s echo memory whose tolerance comes from the speaker's own step. Only a burst's final level is remembered (`AUD-80`). Console mute mutes the speaker, and nothing auto-unmutes; a console-muted speaker is unmuted only on a deliberate teardown, after our app has stopped. Also new: `GET /api/devices/cast/volume`. **Owner check outstanding:** while casting, turning the console's volume knob changes the speaker, and console mute silences the speaker. 🟡 **NEW 2026-09-29 (found by the `AUD-80` builder) — the console cannot change a Cast speaker's volume.** Cast audio is tapped before master volume, and nothing sets `GoogleCastOutput.Volume` after construction; only the speaker or Google Home can change it. ✅ **OWNER RULING 2026-09-30: *"I'd like the console volume to be able to change the cast volume."* Buildable; belongs with the casting work (Cast arc, 2c).** 🔬 **Reconfirmed on the box 2026-09-30 (MEASURED, owner's casting baseline on `b64c8cd`): *"changing the volume on the console didn't affect the office speaker."*** — [detail](AUD-81.md)

### AUD-82 — the uncalled `/api/metrics/snapshots` and `/aggregate` endpoints are deleted (the double count did not exist)

| Field | Value |
|---|---|
| Status | ✅ [#738](https://github.com/mmackelprang/RTest/pull/738) (squash `af9bc2b`) — a deletion with no caller left; no owner check applies. Archived 2026-10-04: the row had been ✅ in the live table since 2026-09-30. |
| Plan | ✅ **[#738](https://github.com/mmackelprang/RTest/pull/738)** — no caller remained; deleted rather than fixed. Follow-up **`AUD-86`** (a Diagnostics range that crosses a rollup tier undercounts) |
| Spec / handoff | _no spec doc_ |
| Depends on | — |
| Branch | `fix/aud-82-metrics-snapshot-rollup` |

**Detail: [`queue/AUD-82.md`](AUD-82.md)**

✅ **SHIPPED 2026-09-30 — the uncalled `/api/metrics/snapshots` and `/api/metrics/aggregate` are deleted (and `IMetricsReader`'s two all-time reads; `Radio.Metrics` 2.0.0).** ⛔ **The double count this row was filed for does not exist** — the rollup moves rows, measured on the box; see the dossier § Correction. 🟢 _Filed 2026-09-29 (found by the `UI-2` builder) as "`/api/metrics/snapshots` counts rolled-up data more than once"._ — [detail](AUD-82.md)

### AUD-91 — the band sweep and the BAND view follow the radio's band, not just FM

| Field | Value |
|---|---|
| Status | ✅ [#753](https://github.com/mmackelprang/RTest/pull/753) (squash `27ddec4`) — silent agent UAT on all six bands (dossier); owner UAT passed 2026-10-04, reported by the coordinator. |
| Plan | _one PR: per-band sweep plans, a multi-channel meter, per-band storage, API `?band=` and 409, a band-explicit tune; the BAND view follows the radio's band_ |
| Spec / handoff | _no spec doc — owner request 2026-09-30; design in the dossier_ |
| Depends on | `AUD-76` ✅🔬 (both PRs merged) |
| Branch | `feat/aud-91-band-aware-sweep` |

**Detail: [`queue/AUD-91.md`](AUD-91.md)**

✅🔬 **SHIPPED 2026-10-01 ([#753](https://github.com/mmackelprang/RTest/pull/753)) — the band sweep and the BAND view follow the radio's band, not just FM.** Owner: *"note that the scan function for the radio seems to only scan the FM band. It should scan and adjust the display based on the selected band in the radio control panel."* **Feasibility was measured on the box first:** the dongle is an R820T, and AM and SW below ~24 MHz are not receivable (signal 0, `PLL not locked!`), so they are deferred to `AUD-94` as an owner decision. **What each band does now:** FM is unchanged from `AUD-76` (101 channels, one tune each, `bandmap/fm.json`, tap snap ±400 kHz). WB maps its 7 NOAA channels in 1 tune. AIR maps 1,161 channels at 25 kHz in 146 tunes. VHF maps a ±1 MHz window around the radio's VHF frequency, 161 channels in 11 tunes. AM and SW show their axis and say they are out of this radio's range; Scan is disabled and `POST .../scan?band=` returns 409. One map file per band (`bandmap/<band>.json`); `GET`/`POST /api/radio/bandmap?band=`; `POST /api/radio/frequency` takes an optional `band`. The timer sweeps only the radio's current band. A sweep leaves the radio's band, frequency and step as they were. Squash `27ddec4`, deployed and SHA-verified on both services; a silent agent UAT on the box passed on all six bands (Scan in the UI, map counts 7/1,161/161/101, the radio unchanged after each sweep, taps tune band and frequency, AM/SW 409 and the out-of-range state; see the dossier). **Owner checks outstanding:** per band, the look and touch of the BAND view at the panel; whether the AIR and VHF maps are useful. — [detail](AUD-91.md)

### AUD-100 — Scan Up/Down and the band map share one station list

| Field | Value |
|---|---|
| Status | ✅ [#782](https://github.com/mmackelprang/RTest/pull/782) (squash `aef7169`), deployed and SHA-verified — owner UAT passed 2026-10-04. The box's duplicate `radio:ScanStopThreshold = 100` row was deleted the same day; `radio:scanStopThreshold = 50` is the single live value (dossier). |
| Plan | _one PR; see the dossier_ |
| Spec / handoff | _owner request 2026-10-04 (dossier)_ |
| Depends on | `AUD-76`, `AUD-91` |
| Branch | `feat/aud-100-scan-band-map` |

**Detail: [`queue/AUD-100.md`](AUD-100.md)**

✅🔬 **SHIPPED 2026-10-04 ([#782](https://github.com/mmackelprang/RTest/pull/782)), deployed and SHA-verified; owner by-ear and BAND-view checks outstanding.** On the box, Scan hopped between the fresh FM map's stations, and fell back to live seek on a stale map. ⚠ The seek-observed upsert was not exercised on the box: the box's `ScanStopThreshold` is 100, so the live seek made no stop (dossier § Box UAT). **Owner request, 2026-10-04: Scan Up/Down and the band map share one station list.** Scan jumps to the next mapped station when the band map is fresh (live seek otherwise), and each station a live seek finds is added to the map as seek-observed, never overriding a sweep. Details: [`docs/queue/AUD-100.md`](AUD-100.md).

### OPS-12 — the deploy proves its transport before stopping anything, and the rsync/scp choice is explicit per host (D-C)

| Field | Value |
|---|---|
| Status | ✅ [#682](https://github.com/mmackelprang/RTest/pull/682) (squash `4adfbe9`, with `OPS-13`). Deploys since have used it; e.g. the 2026-10-02 deploy of `8df918b` reported `Verified` on both services and a live kiosk. Archived 2026-10-04: the row still read 🚧 BUILT. |
| Plan | 🚧 **BUILT 2026-09-28 on `fix/ops-13-ops-12-deploy-safety` (with `OPS-13`, one PR — D-C: keep rsync, make the choice explicit).** New step 1.5 decides the transport (`-Transport rsync\|scp\|auto`; auto = scp on Windows, rsync elsewhere when on PATH), prints the reason, and PROVES it before step 2 stops anything: ssh reachability, box prerequisites (`rsync`, `curl`, `sudo -n`), then an `rsync -n` dry run of the real API sync or a one-byte `scp` probe. Any failure exits 1 with *"Nothing was stopped"*. `Get-Command rsync` no longer chooses anything on its own. Measured on the Linux dev box with `-NoRestart` (build + pre-flight + sync, services untouched): rsync path OK; scp path in the dossier. ⛔ NOT auto-mergeable — owner reviews. _plan TBD — ⛔ **THREE STACKED DEFECTS, MEASURED BY DRY RUN, NOT INFERRED — and EACH FIX REVEALS THE NEXT.** (1) `'D:\...\api/'` → **`The source and destination cannot both be remote`**: MSYS2 rsync parses `D:` as a **hostname**, and **the script does NO path conversion** — `:220`/`:250` pass `${ApiPublishDir}/` raw. (2) `'/d/.../api/'` → **`dup() in/out/err failed`**: MSYS2 rsync **cannot drive native Windows OpenSSH**. (3) `+ -e /usr/bin/ssh` → **`Host key verification failed`**: MSYS2 ssh has its **own** `known_hosts`/`config`/identity. ⛔ **A Builder who fixes only the path will re-run the deploy, stop the services, and fail at `dup()` — a SECOND outage caused by the fix** · ⭐ **STRONGLY CONSIDER DELETING THE BRANCH rather than fixing it** — scp is the only transport that has ever worked here and rsync has **zero** successful executions; deleting removes a trap instead of arming it better_ · ⛔ **NOT auto-mergeable** — production deploy path |
| Spec / handoff | _no spec doc — ⛔ **DO NOT VALIDATE THIS ROW BY RUNNING THE DEPLOY.** Step 2 stops services before step 3 is reached, so **every failed attempt is an outage**. Use `rsync -n` against a scratch remote path, as the three measurements above did · ⭐ **The INDEPENDENT defect, and arguably the bigger one: the transport is never proven reachable BEFORE the step that stops things.** That ordering converts any sync error into an outage and would bite the tar/scp paths identically — **fix it even if rsync is deleted** · ⭐ **General lesson: installing a tool ARMED an untested code path.** A capability probe that silently switches transports is a landmine wherever the alternative has never been exercised. ⭐ **`Get-Command rsync` ran, passed, and answered a DIFFERENT QUESTION than the one being asked** — it proved rsync EXISTS; it was read as "rsync WORKS here" · ⚠ **Mitigation in place is NOT a fix**: `C:\Users\mark\bin\rsync.cmd` renamed to `rsync.cmd.disabled-broken-transport` — **workstation-local, invisible to the repo, and re-armed by anyone who installs rsync by any route**_ |
| Depends on | — _(no row dependency. ⚠ **Related to `OPS-9`** — that row's per-call `$LASTEXITCODE` capture is why this failure REPORTED HONESTLY (`API sync failed!`) instead of claiming success. ⭐ **`OPS-9` worked exactly as designed; it is the reason this was diagnosable at all.**)_ |
| Branch | `fix/ops-12-deploy-transport-preflight` |

**Detail: [`queue/OPS-12.md`](OPS-12.md)**

🔴 **NEW 2026-09-09 — the rsync branch of `Deploy-ToLinux.ps1` has NEVER executed, and the first attempt TOOK THE APPLIANCE DOWN.** `Get-Command rsync` (`:178-185`) picks the transport; rsync had never been on PATH, so **every successful deploy in project history took the scp fallback**. ⛔ **NOT an unrelated shim — an OWNER DECISION for RotaryPhone deploy safety** (corrected; the `rsync.cmd` shim + persistent PATH change were installed so deploys would use rsync instead of the tar-pipe fallback). It silently selected a never-run branch. It failed at **[3/4]** — but **[2/4] had already stopped `radio-api` and `radio-web`**, so the console went dark until the units were restarted by hand. — [detail](OPS-12.md) ⭐ **UPDATE 2026-09-28 — the rsync branch EXECUTED SUCCESSFULLY from a Linux host** (dry run first, then PR #677's deploy, `f409bb9` on both services): all three defects above are Windows/MSYS2 artifacts, so "delete the branch" should be re-weighed as "make the per-host choice explicit". The ordering defect stands, now joined by `OPS-13`. See the row file's update section.

### OPS-13 — the deploy verifies the SHA from the box, and a failed check no longer leaves the panel dark

| Field | Value |
|---|---|
| Status | ✅ [#682](https://github.com/mmackelprang/RTest/pull/682) (squash `4adfbe9`, with `OPS-12`). Deploys since have used it; e.g. the 2026-10-02 deploy of `8df918b` reported `Verified` on both services and a live kiosk. Archived 2026-10-04: the row still read 🚧 BUILT. |
| Plan | 🚧 **BUILT 2026-09-28 on `fix/ops-13-ops-12-deploy-safety` (with `OPS-12`, one PR).** Both halves: (1) step 4 reads `/api/health/version` ON THE BOX over ssh (`Get-DeployedSha`), never via the dev host's resolver; (2) the kiosk is relaunched on every path that stopped it — verified, endpoint unreachable, service not active — except a SHA that was REACHED and MISMATCHED, which leaves it down on purpose. Plus `-VerifyOnly`: the step-4 instrument alone, no build/stop/sync; measured against `radio` — reports MISMATCH with exit 1 when `main` is ahead of the box, kiosk liveness printed. ⛔ NOT auto-mergeable — owner reviews. _plan TBD — two independent halves: (1) verify from the box over ssh (`curl localhost:5000/api/health/version`), exactly as the negotiate poll at `:461` already does, so the check has the same answer on every dev host; (2) relaunch the kiosk on every path that stopped it unless the SHA was REACHED and MISMATCHED. ⚠ Do not fix by pinning an IP in the docs; the per-host cure is `/etc/hosts`_ · ⛔ **NOT auto-mergeable** — production deploy path; validate with `-NoRestart` first |
| Spec / handoff | _no spec doc_ |
| Depends on | — _(sibling of **`OPS-12`**: both are sequencing outages, not broken binaries; fix together or one dark-panel path remains)_ |
| Branch | `fix/ops-13-deploy-verify-from-box` |

**Detail: [`queue/OPS-13.md`](OPS-13.md)**

🟠 **NEW 2026-09-28 — a failed SHA verification exits the deploy BEFORE the kiosk relaunch, so a dev-host DNS miss turned a SUCCESSFUL deploy into a dark panel.** First deploy from a Linux host (PR #677 → `f409bb9`): steps 1–4 landed, both services on the right SHA by IP — but `Deploy-ToLinux.ps1:472/:508` build `http://${TargetHost}:5000/...` for `Invoke-RestMethod`, and the bare name `radio` does not resolve on that host outside `~/.ssh/config`. Ten misses, `exit 1` at `:492`, and the relaunch at `:561` never ran; `radio-kiosk.service` inactive, 0 connections, until `radio-kiosk-launch` by hand. ⭐ **A false-NEGATIVE gate: the deploy claimed failure and had succeeded.** — [detail](OPS-13.md)

### AUD-94 — all-band reception on the NESDR SMArt v5 (parent of AUD-99, AUD-101..104)

| Field | Value |
|---|---|
| Status | ✅ Closed 2026-10-12 with all its children: `AUD-99` [#800](https://github.com/mmackelprang/RTest/pull/800), `AUD-101` [#801](https://github.com/mmackelprang/RTest/pull/801), `AUD-102` [#802](https://github.com/mmackelprang/RTest/pull/802), `AUD-103` [#803](https://github.com/mmackelprang/RTest/pull/803); `AUD-104` closed with no change ([#799](https://github.com/mmackelprang/RTest/pull/799)). Archived 2026-10-12: the row still read 🔒 (parent). |
| Plan | _parent: closes when `AUD-99`, `AUD-101`–`AUD-104` are closed. The PR 4 dimmed-pill UI stays declined_ |
| Spec / handoff | [`known-issues` § All-band reception](../../docs/known-issues-and-future-work.md) |
| Depends on | `AUD-99`, `AUD-101`, `AUD-102`, `AUD-103`, `AUD-104` |
| Branch | — |

**Detail: [`queue/AUD-94.md`](AUD-94.md)**

✅ **HOLD LIFTED 2026-10-11: hardware installed** (Nooelec NESDR SMArt v5, serial `56001418`, HF/VHF diplexer with an AM and an FM antenna). **Parent row; not claimable itself.** The work is `AUD-99` → `AUD-101` → `AUD-102` → `AUD-103`, plus `AUD-104`. _(Was, 2026-10-02 to 2026-10-11:)_ ⛔ **ON HOLD 2026-10-02 BY OWNER RULING — waits on the all-band hardware; do not claim.** Owner: *"#4 - keep as it is. Once I have the new hardware, we'll execute the roadmap item."* AM and SW stay as they are: option 1 (the dimmed `UNAVAILABLE` pills, the preset-bar spec's PR 4) is **declined for now**. The work resumes as the roadmap's *All-band reception* item ([`ROADMAP.md`](../roadmaps/ROADMAP.md) § Queued; hardware spec in [`docs/known-issues-and-future-work.md`](../../docs/known-issues-and-future-work.md) § All-band reception) once the owner has the hardware. _(Was, until 2026-10-02:)_ 🟢 **NEW 2026-10-01 (MEASURED in the `AUD-91` feasibility pass; the hardware options are from the RTL-SDR's documented behaviour, not tried) — owner decision: AM and shortwave on this tuner.** The dongle is a generic RTL2832U with an R820T tuner and stock osmocom librtlsdr. AM (600–1710 kHz) and SW at 5/10/15 MHz read signal 0 with `[R82XX] PLL not locked!`; 23/25 MHz read 0; only 27–29 MHz reaches a noise floor. The tune does not fail, so selecting AM or SW in the radio control panel plays silence with no explanation. `AUD-91` made the BAND view say so and disabled Scan there; the panel itself is unchanged. Options: (1) say so in the panel (no hardware); (2) direct sampling (a Q-branch hardware mod plus P/Invoke and capture changes); (3) an HF upconverter; (4) a dongle with HF built in. Options 2–4 change the cabinet's hardware. 📝 **2026-10-01:** the Designer's option-1 UI is ready to build once the owner decides (dim the AM/SW pills, label them `UNAVAILABLE`, and show the reason instead of switching band; [spec](../design-handoffs/2026-10-01-radio-presets-bar-and-band-colour.md) §6, PR 4). ⚠ The band list has no "receivable" flag today — only the band-map data knows (`Mappable`, `UnavailableReason`); where the button gets it is for the Planner. `UI-20` leaves AM/SW as they are. — [detail](AUD-94.md)

### AUD-99 — HF direct sampling on the NESDR SMArt v5: on-box Q-mode probe, then the device layer

| Field | Value |
|---|---|
| Status | ✅ [#800](https://github.com/mmackelprang/RTest/pull/800) (squash `c61bd0d`) — box UAT passed on the no-station criteria (dossier § Box UAT). The FM-after-AM stereo/RDS loss seen once is filed as `AUD-106`. |
| Plan | _✅ **SHIPPED 2026-10-12 — [#800](https://github.com/mmackelprang/RTest/pull/800).** Owner ruling on the FM-after-AM fault (seen once, not reproduced): *"Merge + watchdog row"*, so it is filed as `AUD-106`. Box UAT passed on the no-station criteria. Ready to archive._ _(Was: 🚧 held.)_ HF direct sampling: Q mode on AM/SW, off elsewhere, on all three paths; tune failures propagate (400/503/409). Box UAT passed on `5cc20e5`: AM/SW give noise, not silence; no `PLL not locked` on AM/SW→FM; FM gain after AM equals cold start. Ready to archive._ _(Was: 🚀 in flight.)_ **Unblocked by owner ruling 2026-10-11:** the antenna is the dongle's own passive one, and no AM/SW station is receivable locally (*"Don't make tuning to a real station a requirement"*). Acceptance for `AUD-99`, `AUD-101`, `AUD-102` and `AUD-103` is now deterministic tests plus no-station box checks (Q mode engaged, tunes succeed, noise rather than silence, no `PLL not locked`, FM restored). The 960 kHz crystal spur is a known artifact. Dossier § top._ _(Was, briefly: 🚫 step 0 found no station.)_ _plan TBD. ⚠ HF capability cannot be inferred from the chip (the `AUD-94` box's R820T had no Q wiring): the dossier recommends an `Auto` config keyed on the product string. ⚠ In HF mode the tuner is in standby, so tuner-gain calls must not log Error per tune_ |
| Spec / handoff | [`AUD-94`](AUD-94.md) · [`known-issues` § All-band reception](../../docs/known-issues-and-future-work.md) option C |
| Depends on | — _(⛔ external dependency met: hardware installed 2026-10-11)_ |
| Branch | `feat/aud-99-hf-direct-sampling` (suggested) |

**Detail: [`queue/AUD-99.md`](AUD-99.md)**

🟡 **NEW 2026-10-11 (owner: *"get AM and SW working throughout the system"*; first all-band row) — on-box Q-mode probe FIRST, then the device layer.** Step 0 stops `radio-api` briefly, surveys 530–1710 kHz in direct-sampling Q mode (`rtl_fm -E direct2`; `rtl_power -D` is believed to select the I branch), listens to the strongest local station, then restarts `radio-api` and re-verifies FM. Then: P/Invoke `rtlsdr_set_direct_sampling` / `get_tuner_type`, the product string kept (`RtlSdrDevice.cs:101-104` discards it), an HF mode on `ISdrDevice` (on for AM/SW, off otherwise) in the radio, the live sweep and the idle sweep, the real range instead of `:19,25`, and tune failures that propagate (`RadioReceiver.SetFrequencyInternal` `:436-470` always returns true). — [detail](AUD-99.md)

### AUD-101 — the AM DSP chain: software offset, channel filter, applied AGC, in-channel level

| Field | Value |
|---|---|
| Status | ✅ [#801](https://github.com/mmackelprang/RTest/pull/801) (squash `6c422e6`) — box UAT at night (dossier). Follow-ups filed: `AUD-107` (NFM channel filter), `TEST-12`. |
| Plan | _✅ **SHIPPED 2026-10-12 — [#801](https://github.com/mmackelprang/RTest/pull/801).** 60 kHz software offset, channel filter, applied AGC, and an in-channel level on AM/SW; AIR keeps the wideband level. Box UAT at night: orientation proven on the 960 kHz spur, 1030 kHz about 8 dB over the floor (skywave), CPU on AM 9–12 % against FM 35 %, AIR seek fixed. Ready to archive._ _(Was: 🚀 in flight.)_ _plan TBD. AIR shares the AM path, so check it does not regress. NFM has the same missing filter: follow-up, not folded in_ |
| Spec / handoff | [`AUD-94`](AUD-94.md) |
| Depends on | **`AUD-99`** |
| Branch | `feat/aud-101-am-dsp-chain` (suggested) |

**Detail: [`queue/AUD-101.md`](AUD-101.md)**

🟡 **NEW 2026-10-11 — the AM DSP chain.** AM/SW run at SDR rate = demod rate = 240 kHz (`CalculateRates` `RadioReceiver.cs:1583-1612`), so there is **no channel filter**: the envelope detector hears ±120 kHz. Tuned zero-IF on the carrier, with no offset or NCO. `AgcProcessor` is created (`:157`) and never applied in `ProcessSamples`. Squelch and level come from wideband RMS (`:1714-1722`). Fix: software offset off DC, IQ filter and decimation, AGC, a ~5 kHz audio low-pass, in-channel level; synthetic AM-carrier-plus-tone tests through the full receiver. — [detail](AUD-101.md)

### AUD-102 — bands, API and UI agree about AM and SW

| Field | Value |
|---|---|
| Status | ✅ [#802](https://github.com/mmackelprang/RTest/pull/802) (squash `13a6ec4`). |
| Plan | _✅ **SHIPPED 2026-10-12 — [#802](https://github.com/mmackelprang/RTest/pull/802).** SW starts at 1.711 MHz; a receivable flag through the shared `BandReception`; steps validated (400 with the allowed list); SW shown in kHz everywhere; preset names in display units. The box's FM step went from 25 kHz (an `AUD-95` artifact) to 100 kHz. Ready to archive._ _(Was: 🚀 in flight.)_ _plan TBD. Recommends SW in kHz everywhere and deleting the dead options. Does NOT build the declined dimmed-pill UI_ |
| Spec / handoff | [`AUD-94`](AUD-94.md) |
| Depends on | **`AUD-99`** · coordinate with `AUD-95` (same step path) |
| Branch | `feat/aud-102-am-sw-bands-ui` (suggested) |

**Detail: [`queue/AUD-102.md`](AUD-102.md)**

🟢 **NEW 2026-10-11 — bands, API and UI agree about AM/SW.** AM 530–1710 and SW 1.6–30 MHz overlap at 1.6–1.71 MHz (`FindBandForFrequency` picks AM by list order). `RadioOptions` AM min/max/step are dead config (`DefaultAMFrequencyKHz` is live). No receivable flag on `RadioBandModel`. Steps are not checked against `AllowedStepSizes`. SW renders as 2-decimal MHz, so 5 kHz steps collide (`FrequencyFormatter`, `BandMapText`, `BandAxis`, `FormatRange`, both entry dialogs). `RadioPage`'s step list is static. Unnamed presets read `AM - 1000000`. — [detail](AUD-102.md)

### AUD-103 — band map on AM and SW

| Field | Value |
|---|---|
| Status | ✅ [#803](https://github.com/mmackelprang/RTest/pull/803) (squash `2108bab`). |
| Plan | _✅ **SHIPPED 2026-10-12 — [#803](https://github.com/mmackelprang/RTest/pull/803).** AM plan (14 tunes, 12 kHz DC clearance); SW maps one ITU broadcast segment (`SW 31 m`); the reason comes from the device; HF mode on both sweep paths; the 960 kHz spur is excluded from peaks, Scan, seek and rings. Box UAT passed. Ready to archive._ _(Was: 🚀 in flight.)_ _plan TBD. ⚠ SW axis presentation may need a short Designer answer. ⚠ Check `UI-22` colour thresholds on real AM maps_ |
| Spec / handoff | [`AUD-94`](AUD-94.md) |
| Depends on | **`AUD-99`**, **`AUD-102`** (one receivable source) |
| Branch | `feat/aud-103-am-sw-band-map` (suggested) |

**Detail: [`queue/AUD-103.md`](AUD-103.md)**

🟢 **NEW 2026-10-11 — band map on AM and SW.** `BandSweepPlans.For` has no AM/SW plan, and `UnavailableReason` compares with static device constants (`BandSweepPlans.cs:134-165`). The narrowband ±4 kHz window from `AUD-91` already fits a 10 kHz AM grid (20 channels per tune). SW is recommended as the broadcast segment around the radio's frequency (the VHF precedent). Both sweep paths must request HF mode. — [detail](AUD-103.md)

### AUD-104 — fingerprinting on AM and SW (closed with no change)

| Field | Value |
|---|---|
| Status | ✅ Closed with no change — owner, 2026-10-11: *"Same as FM"*. Recorded in [#799](https://github.com/mmackelprang/RTest/pull/799) (squash `07476b2`). |
| Plan | _owner ruling 2026-10-11 recorded in the dossier: option 3, unchanged; nothing to build_ |
| Spec / handoff | [`AUD-94`](AUD-94.md) |
| Depends on | **`AUD-99`** · owner decision |
| Branch | `feat/aud-104-fingerprint-am-sw` (suggested) |

**Detail: [`queue/AUD-104.md`](AUD-104.md)**

✅ **CLOSED 2026-10-11, NO CODE CHANGE — owner: *"Same as FM"*.** AM and SW fingerprint exactly as FM does today; no gating, no flag. Ready to archive. — _(Was:)_ 🟢 **NEW 2026-10-11 — fingerprinting on AM/SW. ⛔ OWNER DECISION FIRST.** The radio always asks for a lookup (`SoundFlowAudioTap.cs:136-137`) and, as an unknown-start source under #797, uses about 240 calls/hour, the whole cap, on mostly-talk AM and SW. Options in the dossier (off, slower, unchanged, per-band config). The Planner suggests off on AM/SW behind a flag. — [detail](AUD-104.md)

### AUD-105 — POST /api/radio/band restores the band's remembered frequency, not a band edge

| Field | Value |
|---|---|
| Status | ✅ [#805](https://github.com/mmackelprang/RTest/pull/805) — box UAT on the branch build `bc94f65` (dossier). The same pattern in startup restore and preset recall is filed as `AUD-108`. |
| Plan | _plan TBD: one shared band-recall path for the API and the encoder; coordinate with `AUD-95` (step) and `AUD-102` (edges)_ |
| Spec / handoff | _no spec doc_ |
| Depends on | — |
| Branch | `fix/aud-105-band-post-recall` (suggested) |

**Detail: [`queue/AUD-105.md`](AUD-105.md)**

🟢 **NEW 2026-10-11 (MEASURED in the `AUD-99` box UAT; not caused by `AUD-99`) — `POST /api/radio/band` lands on a band edge, not the band's remembered frequency.** FM 97.745 → AM gave **1710 kHz**; SW → FM gave **87.5 MHz**, and the owner's station had to be restored by hand. Band memory (`RadioBandMemoryService`) is used by the encoder selectors and preferences, not by `RadioController.SetBand`. Where the edge value comes from is not yet traced. — [detail](AUD-105.md)

### TEST-12 — VoicemailRowTests no longer depend on the time of day

| Field | Value |
|---|---|
| Status | ✅ [#805](https://github.com/mmackelprang/RTest/pull/805). |
| Plan | _plan TBD: a fixed timestamp in `Vm(...)`, or assert on the duration element only_ |
| Spec / handoff | _no spec doc_ |
| Depends on | — |
| Branch | `fix/test-12-voicemail-row-clock` (suggested) |

**Detail: [`queue/TEST-12.md`](TEST-12.md)**

🟢 **NEW 2026-10-12 (MEASURED once in the `AUD-101` full run; cause read from the test) — `VoicemailRowTests.ZeroDuration_RendersEmDash` fails during the minute 10:00 local time.** The item's time is `DateTime.UtcNow`, rendered as local time; `10:00 PM` contains the forbidden substring `0:00`. Passed when re-run at 22:03. Test-only. — [detail](TEST-12.md)

### AUD-107 — NFM (Weather, VHF) gets the IQ channel filter AUD-101 built for AM

| Field | Value |
|---|---|
| Status | ✅ [#805](https://github.com/mmackelprang/RTest/pull/805) — synthetic tests and box UAT on `bc94f65` (dossier); audio quality by ear is the owner's check (the master was muted). |
| Plan | _plan TBD. No listener has reported a fault on Weather or VHF_ |
| Spec / handoff | [`AUD-101`](AUD-101.md) |
| Depends on | **`AUD-101`** |
| Branch | `feat/aud-107-nfm-channel-filter` (suggested) |

**Detail: [`queue/AUD-107.md`](AUD-107.md)**

🟢 **NEW 2026-10-12 (P3; filed by the `AUD-101` fixer as `AUD-101`'s out-of-scope follow-up; read from code, no box evidence yet) — NFM (Weather, VHF) has no IQ channel filter.** `CalculateRates` gives SDR rate = demod rate = 240 kHz for a 12.5 kHz NFM channel, so no IQ decimator is built and the FM demodulator sees the whole ±120 kHz capture: the defect `AUD-101` fixed for AM. Pattern: `AUD-101`'s `AmChannelizer` (mix, filter, decimate in one pass). ⚠ Keep the wideband signal-strength scale on these tuner-mode bands (`AUD-101` had to move AIR back to it after the box). — [detail](AUD-107.md)

### AUD-106 — FM acquisition watchdog: instrument every FM start, snapshot a miss, recover a known station

| Field | Value |
|---|---|
| Status | ✅ [#806](https://github.com/mmackelprang/RTest/pull/806) — box UAT on `aa502f6`: 20 AM/SW→FM returns logged, 0 watchdog fires (dossier). The fault has not recurred, so recovery on the box is unexercised; the stereo detector's noise false-positive is `AUD-109`. |
| Plan | _plan TBD: a mono station without RDS must not trigger it; decide the trigger in the plan_ |
| Spec / handoff | _no spec doc_ |
| Depends on | `AUD-99` ✅ ([#800](https://github.com/mmackelprang/RTest/pull/800)) |
| Branch | `feat/aud-106-fm-decode-watchdog` (suggested) |

**Detail: [`queue/AUD-106.md`](AUD-106.md)**

🟡 **NEW 2026-10-12 (owner ruling on #800: *"Merge + watchdog row."*; MEASURED once, not reproduced) — FM stereo/RDS-loss watchdog.** At 00:15:19 UTC, after about 7 min on AM, a switch back to FM decoded **no pilot and no RDS** on 97.745, 94.7 and 92.3 MHz while IQ flowed (signalStrength per station). FM→FM retunes did not help; a service restart did. About 50 replays on `0028577` all recovered in 1 s. Instrument every FM (re)start's pilot and RDS outcome with a one-shot diagnostic snapshot, then add a rate-limited watchdog: re-run the band setup, then reopen the device. — [detail](AUD-106.md)

### TEST-10 — the BT auto-switch tests rendezvous on the service's own signals instead of racing a wall clock

| Field | Value |
|---|---|
| Status | ✅ [#808](https://github.com/mmackelprang/RTest/pull/808) (squash `6916428`, *"auto-switch survives a cancelled probe and a node that lands mid-probe (TEST-10)"*). |
| Plan | _plan TBD — ⭐ **`CLAUDE.md` § Test Timing ALREADY DOCUMENTS THIS EXACT SHAPE, and `TEST-4`/`BluetoothCaptureWatchdogTests` is the worked precedent** (13/200 under CPU saturation, once red on `main` at `2a81f56`; the test-only fix parked the watchdog on entry to every poll so polls were **counted rather than timed** → 200/200). **Read that file's class-level `<remarks>` first** · ⛔ **DO NOT raise the delay** — `CLAUDE.md`: *"raising a timeout converts a flaky test into a SLOW flaky test; the failure rate drops but never reaches zero"* · ⚠ **Check the SIBLING tests in the same file** — the one above it does `await Task.Delay(150)` against the same probe loop. **Fixing one and leaving three is how this returns**_ · likely auto-mergeable — test-only, no hardware |
| Spec / handoff | _no spec doc — ⚠ **it fails in the DANGEROUS direction**: `CLAUDE.md` notes a timing dependency is only hazardous when starvation can flip the assertion to **fail**, and a bounded negative check that starvation merely weakens is safe. **This one flips to fail** · ⭐ **Why P2 and not P1**: it passed **3/3 in isolation** and on **three prior full-suite runs** of the same branch, and the branch that caught it touched only docs, CSS, `.gitattributes` and one `Radio.Web.Tests` regex — **it cannot have been caused by that change** · ⛔ **But it is NOT in the documented known-failing set**, so it must not decay into background noise the way a known flake does — **that is the whole reason this row exists** · ⭐ **Assert the fix by REPEAT COUNT UNDER LOAD, not one green run** — `TEST-4`'s standard was **200 iterations under CPU saturation**, before and after. **A single pass proves nothing: the test already passes most of the time, which IS the problem**_ |
| Depends on | — _(no row dependency. ⚠ **Sibling of `TEST-4`**, same file family, same anti-pattern, same fix technique.)_ |
| Branch | `fix/test-10-autoswitch-probe-rendezvous` |

**Detail: [`queue/TEST-10.md`](TEST-10.md)**

✅ **FIXED by branch `fix/bt-autoswitch-probe-and-race`, ready to archive once merged: 200/200 under CPU saturation on 32 cores, Linux, 2026-11-05.** — 🟡 **NEW 2026-09-09 — `NodeArrivesAfterProbe_SwitchesViaEvent` races a wall clock against a wall clock, and it failed a real merge gate.** The test sleeps `Task.Delay(500)` and assumes the production probe loop (`probeMs: 200`) has since expired and subscribed. **No rendezvous between those two clocks.** Surfaced during `UX-1`'s gate on a branch containing **zero `Radio.Infrastructure` files**. — [detail](TEST-10.md)

### UI-37 — House Audio tab: whole-house rooms and controller settings on the panel

| Field | Value |
|---|---|
| Status | ✅ [#809](https://github.com/mmackelprang/RTest/pull/809) (squash `e28ba4f`), merged 2026-11-06; owner panel UAT passed 2026-11-06. Deployed — the box runs `f3aa2a8` (verified 2026-12-01). The "not deployed, not merged" in the prose below is history. |
| Plan | _built from the `RNET-CONSOLE-UI` design_ |
| Spec / handoff | [`integrations.md` § 4](../../docs/integrations.md) |
| Depends on | **`feat/house-audio-routes` on the controller** |
| Branch | `feat/house-audio-tab` |

**Detail: [`queue/UI-37.md`](UI-37.md)**

🚧 **BUILT 2026-11-05, HELD for owner panel UAT; not deployed, not merged.** The House Audio tab on `/system`: rooms, room settings and Controller settings for the whole-house amp. — [detail](UI-37.md)

### ARCH-1 — Web stops referencing Infrastructure; per-area solution filters

| Field | Value |
|---|---|
| Status | ✅ [#833](https://github.com/mmackelprang/RTest/pull/833) (squash `fc65ab7`), merged 2026-12-02. Deployed with `5cff831`; owner box check passed 2026-12-02 (`:5002/api/health/version` on `5cff831`, `radio-web` active, kiosk live with 14 connections, new `web-20261202.txt` lines with 0 `[ERR]`/`[FTL]`, both hubs connected). The "not deployed" in the prose below is history. |
| Plan | _scope in dossier_ |
| Spec / handoff | [ADR-037](../../docs/decisions/DECISION-LOG.md) |
| Depends on | — |
| Branch | `refactor/arch-1-web-graph` |

**Detail: [`queue/ARCH-1.md`](ARCH-1.md)**

✅🔬 **SHIPPED 2026-12-02 in [#833](https://github.com/mmackelprang/RTest/pull/833); not deployed — owner box check outstanding (after a deploy: `radio-web` active, `:5002/api/health/version` on the merge SHA, kiosk live, new lines in `/opt/radio-console/logs/web-*.txt`).** `Radio.Web` no longer references `Radio.Infrastructure`; `Serilog` 4.4.0 pinned directly in Web and `RTLSDRCore` referenced directly by `Radio.Web.Tests`, both of which had arrived through it. Web's publish output loses 27 files (the audio stack), no remaining package changes version. `Web.slnf`, `Tuner.slnf`, `Libraries.slnf` added. Test-project references checked: `Radio.IntegrationTests` → Configuration and Fingerprinting were unused (both still transitive) and are removed; the two candidates the plan named are used and stay. — **Web stops referencing Infrastructure; per-area solution filters** (ADR-037 step 1). — [detail](ARCH-1.md)

### ARCH-4 — Radio.Fingerprinting drops Radio.Core; its tests drop Infrastructure

| Field | Value |
|---|---|
| Status | ✅ [#838](https://github.com/mmackelprang/RTest/pull/838) (squash `7282211`), merged 2026-12-03 by the owner. Deployed and verified the same day; box checks passed 2026-12-03 (owner: recognition, file playback, casting, Bluetooth art; play history, cache art, AVRCP precedence and log level read off the box on `39c9b23`). The "owner should confirm" in the prose below is history: the owner accepted the moved types by merging. |
| Plan | _scope in dossier_ |
| Spec / handoff | [ADR-037](../../docs/decisions/DECISION-LOG.md) |
| Depends on | ARCH-3 |
| Branch | `refactor/arch-4-recognition` |

**Detail: [`queue/ARCH-4.md`](ARCH-4.md)**

✅🔬 **SHIPPED 2026-12-03 (merged in [#838](https://github.com/mmackelprang/RTest/pull/838), `7282211`; deployed and verified on the box the same day). The owner accepted moving the 25 recognition types out of `Radio.Core` instead of the "small contracts the host adapts" this row approved, by merging it (dossier § Decisions). Outstanding (owner): the box checks in the dossier — song recognition, play history, Bluetooth metadata and art.** `Radio.Fingerprinting`'s only project reference is `Radio.Metrics`: the 25 recognition types it took from `Radio.Core` moved into it unchanged, and the album-art cache is reached through its own `ICoverArtCache`, which the host's `AlbumArtCacheService` implements. `Radio.Fingerprinting.Tests` drops Infrastructure and joins `Libraries.slnf`. Not renamed to `Radio.Recognition` (dossier). — **Make Recognition standalone: `Radio.Fingerprinting` gets its own small contracts, the host adapts them to `Radio.Core`** (ADR-037 step 4). — [detail](ARCH-4.md)

### ARCH-2 — Windows Bluetooth in its own project; Infrastructure single-TFM

| Field | Value |
|---|---|
| Status | ✅ [#834](https://github.com/mmackelprang/RTest/pull/834) (squash `5cff831`), merged 2026-12-02. Deployed with `5cff831`; box checks passed: version and Bluetooth status 2026-12-02 (owner), and a phone connecting and playing 2026-12-03 (owner's ARCH-5a live UAT on `39c9b23`, which contains this row). The "Outstanding (owner)" in the prose below is history. |
| Plan | _scope in dossier_ |
| Spec / handoff | [ADR-037](../../docs/decisions/DECISION-LOG.md) |
| Depends on | ARCH-1 |
| Branch | `refactor/arch-2-windows-bt-project` |

**Detail: [`queue/ARCH-2.md`](ARCH-2.md)**

✅🔬 **SHIPPED 2026-12-02 in [#834](https://github.com/mmackelprang/RTest/pull/834) and deployed (box on `5cff831`, verified by the owner 2026-12-02). Box checks passed: `:5000/api/health/version` on `5cff831`, `/api/bluetooth/status` answers (`isAvailable`, `state: On`, paired phone listed). Outstanding (owner): a phone connects and plays.** The Windows Bluetooth code is `src/Radio.Bluetooth.Windows`; `Radio.Infrastructure` is `net10.0` on every host and `WINDOWS_TARGET` is gone. The platform choice is a run-time seam (`IPlatformBluetoothServiceFactory`, registered by Radio.API on its Windows TFM only); Linux registrations are unchanged (same 135 descriptors). **Windows warning baseline 46 → 32**, the 14 having been Infrastructure's Windows-TFM duplicates; Linux stays 32. No build-time saving on Windows. The linux-x64 publish loses `InTheHand.Net.Bluetooth.dll` and `Linux.Bluetooth.dll`, both unused on Linux, hence 🔬. — **Windows Bluetooth into its own project, so `Radio.Infrastructure` is single-TFM; re-measure the Windows warning baseline** (ADR-037 step 2). — [detail](ARCH-2.md)

### ARCH-3 — Carve the leaves out of Infrastructure: Radio.Audio.Dsp, Radio.Weather, Radio.Display (3a), Radio.Input (3b), Radio.Audio.Cast (3c)

| Field | Value |
|---|---|
| Status | ✅ Three PRs: 3a [#835](https://github.com/mmackelprang/RTest/pull/835) (`f772c89`), 3b [#836](https://github.com/mmackelprang/RTest/pull/836) (`bc5c61a`), 3c [#837](https://github.com/mmackelprang/RTest/pull/837) (`e741a6f`), merged 2026-12-02. Deployed with `e741a6f` the same day; box checks passed 2026-12-03 on `39c9b23` (owner: casting; visualizer and sleep screens; knobs). The "Outstanding (owner)" in the prose below is history. |
| Plan | _scope in dossier; split 3a/3b/3c_ |
| Spec / handoff | [ADR-037](../../docs/decisions/DECISION-LOG.md) |
| Depends on | ARCH-2 |
| Branch | `refactor/arch-3a-dsp-weather-display` (3a), `refactor/arch-3b-input` (3b), `refactor/arch-3c-cast` (3c) |

**Detail: [`queue/ARCH-3.md`](ARCH-3.md)**

✅🔬 **SHIPPED AS THREE PRs (owner split, 2026-12-02): 3a `Radio.Audio.Dsp` + Weather/Display (merged in [#835](https://github.com/mmackelprang/RTest/pull/835), `f772c89`); 3b Input (merged in [#836](https://github.com/mmackelprang/RTest/pull/836), `bc5c61a`); 3c Cast (merged in [#837](https://github.com/mmackelprang/RTest/pull/837), `e741a6f`). Box checks: 3c Cast passed (owner, 2026-12-03, on `39c9b23`). Outstanding (owner): 3a (visualizer, sleep forecast) and 3b (encoders), dossier.** 3a: `src/Radio.Audio.Dsp` (Visualization; `Radio.AudioAnalysis` sits beside it, unmerged), `src/Radio.Weather`, `src/Radio.Display`, each with its tests split out of `Radio.Infrastructure.Tests` (290 moved, none lost) and `Leaves.slnf`. 3b: `src/Radio.Input` with `tests/Radio.Input.Tests` (315 moved, none lost); its `RadioBandSwitch` edge goes through `IRadioBandSwitch` (`Radio.Core`), which Infrastructure implements; registration order unchanged. 3c: `src/Radio.Audio.Cast` with `tests/Radio.Audio.Cast.Tests` (251 moved, none lost); `ICastDeviceCache` (Cast) and the tap-diagnostics interfaces and `AudioOutputBase` (`Radio.Core`) replace its three Infrastructure edges; `Radio.Audio.Cast` held at Warning like the `Radio.Infrastructure.Audio` it came from. — **Carve out the leaves only DI uses — Visualization, Input, Weather/Display, then Cast — each with its tests split out of `Radio.Infrastructure.Tests`** (ADR-037 step 3). — [detail](ARCH-3.md)

### ARCH-5 — Split the audio core: 5.0 + 5a in-place seams, 5b Radio.Audio.SoundFlow (5c/5d/5f parked)

| Field | Value |
|---|---|
| Status | ✅ Two PRs: 5a [#840](https://github.com/mmackelprang/RTest/pull/840) (`39c9b23`), 5b [#844](https://github.com/mmackelprang/RTest/pull/844) (`997aca4`), merged 2026-12-03. Each deployed the same day; box checks passed (owner: 5a live UAT on `39c9b23`; 5b audio checks on `997aca4`). 5c, 5d, 5f parked; 5g not done; 5e not scheduled (dossier § Not done). |
| Plan | [plan](ARCH-5-plan.md) |
| Spec / handoff | [ADR-037](../../docs/decisions/DECISION-LOG.md) |
| Depends on | ARCH-4 |
| Branch | `refactor/arch-5a-seams` (5a), `refactor/arch-5b-engine` (5b) |

**Detail: [`queue/ARCH-5.md`](ARCH-5.md)**

✅ **RE-SCOPED 2026-12-03 by its plan (owner: "continue"): 5.0 re-measure + 5a in-place seams now (break the engine ↔ Bluetooth and Sources ↔ Services cycles inside Infrastructure); 5b engine carve optional; Tuner, Bluetooth, Abstractions parked until a second consumer exists or the open Bluetooth/SDR rows close. 5.0 + 5a SHIPPED 2026-12-03 (merged in [#840](https://github.com/mmackelprang/RTest/pull/840), `39c9b23`; deployed; owner live UAT passed all four box checks the same day); the engine layer compiles alone. 5b (the engine carve, `Radio.Audio.SoundFlow`) SHIPPED 2026-12-03 on the owner's "Dispatch 5b" (merged in [#844](https://github.com/mmackelprang/RTest/pull/844), `997aca4`; deployed; owner box checks passed the same day). CLOSED 2026-12-03: 5c Tuner, 5d Bluetooth and 5f Abstractions parked, 5g not done, 5e not scheduled (dossier § Not done).** — **Split the audio core: contracts out of `Radio.Core`, the Sources ↔ Services cycle broken, SoundFlow / Tuner / Bluetooth moved out. Highest risk; measure `ARCH-1`/`ARCH-2` savings first** (ADR-037 step 5). — [detail](ARCH-5.md)

### UI-38 — Spotify's own recently played list, on Home and `/history`

| Field | Value |
|---|---|
| Status | ✅ [#855](https://github.com/mmackelprang/RTest/pull/855). Owner's check passed 2026-12-28 on `c9891766`. |
| Plan | _no plan_ |
| Spec / handoff | — |
| Depends on | [#853](https://github.com/mmackelprang/RTest/pull/853) |
| Branch | `feat/spotify-history-stations` |

**Detail: [`queue/UI-38.md`](UI-38.md)**

✅ **SHIPPED 2026-12-28 in [#855](https://github.com/mmackelprang/RTest/pull/855) (owner: *"showing spotify history on the recently played panel directly from spotify"*) — while Spotify is the source, the History tab shows Spotify's own recently played list, fetched when looked at and never stored.** The console keeps no Spotify history because Spotify's terms forbid it, so the tab now lists only other sources and doesn't say why. The feed already works (`/api/spotify/library/Recent`). — [detail](UI-38.md)

### UI-39 — start a Spotify station from a song in the history

| Field | Value |
|---|---|
| Status | ✅ [#855](https://github.com/mmackelprang/RTest/pull/855). Owner's check passed 2026-12-28 on `c9891766`. |
| Plan | _no plan_ |
| Spec / handoff | — |
| Depends on | `UI-38` |
| Branch | `feat/spotify-history-stations` |

**Detail: [`queue/UI-39.md`](UI-39.md)**

✅ **SHIPPED 2026-12-28 in [#855](https://github.com/mmackelprang/RTest/pull/855) (owner: *"a button to play a Spotify radio station based on a particular song"*) — one button per song in the console's own history, on Home and `/history`.** Starts at once on a clear match, asks if there is none. — [detail](UI-39.md)

### UI-40 — a phone remote for the console

| Field | Value |
|---|---|
| Status | ✅ [#856](https://github.com/mmackelprang/RTest/pull/856). Owner's check passed 2026-12-29 on `2a9c0eca`. |
| Plan | [plan](../../docs/superpowers/plans/2026-12-29-phone-remote.md) |
| Spec / handoff | [design](../../docs/superpowers/specs/2026-12-29-phone-remote-design.md) |
| Depends on | — |
| Branch | `feat/phone-remote` |

**Detail: [`queue/UI-40.md`](UI-40.md)**

✅ **SHIPPED 2026-12-29 in [#856](https://github.com/mmackelprang/RTest/pull/856) (owner: *"a phone app that will let me control grandpa's console from my phone"*) — `/remote`, a page of the console's web app for phones on the house WiFi.** Volume, transport, input, output, radio, music and history. — [detail](UI-40.md)

### AUD-117 — a Cast speaker's report muted the console

| Field | Value |
|---|---|
| Status | ✅ [#857](https://github.com/mmackelprang/RTest/pull/857) (`414122e6`). Owner's check passed 2026-12-29 on `2a9c0eca`. |
| Plan | _no plan_ |
| Spec / handoff | — |
| Depends on | — |
| Branch | `fix/cast-close-mutes-console` |

**Detail: [`queue/AUD-117.md`](AUD-117.md)**

✅ **SHIPPED 2026-12-29 in [#857](https://github.com/mmackelprang/RTest/pull/857) (owner: *"switching from cast to soundbar loses audio"*) — a speaker's answer to the console's own mute is no longer copied back as if it were made on the speaker.** — [detail](AUD-117.md)

### UI-41 — an RC button that shows a QR code for the phone remote

✅ **SHIPPED 2026-12-29 in [#859](https://github.com/mmackelprang/RTest/pull/859) (owner: *"add an icon to the top bar (RC) ... that will bring up a QR code"*) — a button in the console's top bar shows a code that opens the phone remote.** It closes after 30 s or on a tap outside. **Owner check passed 2026-12-29** on `2da3d9ce`: *"The QR code works."* How to use it: [phone-remote.md](../../docs/phone-remote.md).

### AUD-118 — a Cast speaker's old level was copied to the console

✅ **SHIPPED 2026-12-29 on `fix/cast-first-volume` — the level a speaker held before the console's change is no longer copied back when the speaker repeats it just afterwards.** Found in the box log, not reported by the owner. — [detail](AUD-118.md)
