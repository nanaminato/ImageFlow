# ImageFlow

[中文](README.md) | English

For annotated interface screenshots, see the [Chinese README](README.md#界面预览).

A reusable, local-first image-generation engine built with **.NET 10, ASP.NET Core, EF Core SQLite, Angular 22.3.0, Angular Material and NgRx Signal Store 22**. Angular's stable npm `latest` tag was verified on 2026-11-19; the lockfile pins the resolved dependencies.

## Import a collection

In **Create collection → Import collection**, download the template or upload a UTF-8 JSON file (up to 1 MiB) such as `{"theme":"Coastal watercolor","prompts":["A harbor at sunrise","Sea mist over a rocky headland"]}`. Provide a nonblank theme of up to 2,000 characters and 1–20 nonblank prompts of up to 8,000 characters each. The app saves a draft and opens it for review. Import makes no provider calls and creates no queue job. API clients can send the same JSON to `POST /api/v1/plans/import`.

## Configured defaults

In **Settings**, **Use configured defaults** fills the form from the effective server configuration for prompt and image models, dimensions, quality, complexity, concurrency, and the maximum number of attempts per image. Review the form and save to persist your choices. The attempt limit includes the first request and applies to newly queued jobs. The shipped `appsettings.json` contains the non-secret defaults and starts in Mock mode. Use **Settings → Configure provider** to select OpenAI or a compatible gateway, enter your API key, and provide the compatible gateway HTTPS URL. The UI saves credentials in protected local files and SQLite stores only credential references. On Windows, the encryption key ring is protected using DPAPI and access to its directory is restricted to the service account. If the app cannot read the stored credentials, it starts in Mock mode so the provider can be configured again. Saved provider settings take precedence over file defaults.

For an OpenAI-compatible provider, **Settings → Edit gateway** lets the local operator change the HTTPS base URL and the prompt and image model lists. The app uses configuration-file values until the first edit, then reads the saved SQLite override across restarts. Saving requires an idle provider and uses the configured gateway credential for subsequent requests. Queued jobs retain their endpoint and model snapshots.

## Prompt planning model

For a non-Mock provider, open **Settings → Prompt model** to select the model for new plans. Official OpenAI options include GPT-6 Luna, GPT-6.1 Terra/Sol, GPT-6.2 Sol/Astra, and GPT-6.3 Astra, subject to project access. Compatible gateways expose only models declared under `CompatibleCapabilities:PromptModels` for Responses JSON Schema. Saved choices apply immediately and persist in SQLite. If a saved choice is unavailable under the current provider, the configured `Engine:PromptModel` is used.

## Implemented

- Theme → persisted prompt plan → editable review → idempotent finite job → generated image gallery/download.
- Separate prompt-planning and image-generation interfaces, deterministic Mock provider, and official OpenAI HTTP API adapters (Responses + Images).
- SQLite-backed jobs, prompt snapshots, task transitions, attempts, retry deadlines, image paths and raw provider image-usage metadata. Versioned EF migrations apply on startup.
- SQLite-persisted live image concurrency (1–8), pause/resume/cancel, restart recovery, explicit uncertain outcomes, rate-limit backoff and Retry-After.
- Finite and continuous generation with immutable per-job estimates, quantity ceilings and atomic estimated-budget reservations.
- REST, OpenAPI JSON, health checks, SSE job snapshots, structured JSON console logs and local development CORS.
- Angular prompt editor, queue controls, attempt/error details, live progress and image collection.

Mock mode is the default. Its generated images are **labeled SVG previews**, not AI-generated images. Startup and automated tests make no paid requests. OpenAI mode makes paid calls only when you explicitly plan or enqueue work.

## Requirements and setup

Install .NET SDK 10 and Node.js 24.15+ (tested: SDK 10.0.400, Node 24.15.0, npm 11.12.1). Use one API process per database; distributed/multiple-worker hosting is not supported.

From the repository root:

```powershell
dotnet restore
dotnet build
dotnet test --no-restore
npm ci --prefix src/frontend/imageflow-web
npm test --prefix src/frontend/imageflow-web
npm run build --prefix src/frontend/imageflow-web
```

Start the API in one terminal:

```powershell
dotnet run --project src/backend/ImageFlow.Api --launch-profile http
```

Start Angular in another:

```powershell
npm start --prefix src/frontend/imageflow-web
```

Open [the UI](http://localhost:4200), enter a theme, plan 1–20 prompts, edit them, then select **Save & queue collection**. Use **Settings** in the header to open the engine-settings dialog for concurrency and the per-image estimate; configuration stays out of the main workspace. Progress and image results update automatically. Existing plans and jobs reload after a refresh. API listens on [localhost:5080](http://localhost:5080); [health](http://localhost:5080/health) and [OpenAPI](http://localhost:5080/openapi/v1.json) are available. Angular's development proxy forwards `/api` to the API.

Default data is `src/backend/ImageFlow.Api/data/`: SQLite database and `images/` files. Keep both together when backing up (stop the API first). Configure an absolute `Engine__DataDirectory` to move it. Never commit data or credentials. Relative data paths resolve from the API content root.

The workspace uses four independently addressable pages:

| Page | Route | Management features |
| --- | --- | --- |
| Create collection | `/create` (default) | Theme/count draft and planning; successful planning opens the new plan |
| Prompt management | `/prompts?plan=<id>` | Search saved plans, filter Draft/Queued, edit/save prompts, choose finite/continuous limits and queue |
| Queue management | `/queue?plan=<id>` | Filter by plan/status or search job ID/theme/prompt; progress, pause/resume/cancel, manual review; links to prompts and results |
| Collection library | `/gallery?job=<id>` | Browse/download images, search prompt/theme and filter by generation job |

The shared navigation remains visible on each page. A parent workspace Store owns one initialization/SSE subscription and preserves unsaved prompt edits while navigating. The creation draft and per-plan generation settings also survive page switches within this open workspace. A full reload restores persisted server data; unsaved drafts and text/status filters are intentionally session-only. Plan/job URL filters can be bookmarked and survive reload. After successful enqueue, the UI opens that plan's queue. Failed operations stay on their page and show the error. Opening a management page never enqueues or retries work.

Desktop uses a compact sidebar workbench; at 900px and below navigation reflows into a top bar, and narrow screens use a two-column image grid. Headers, filters and panels use compact spacing while forms retain touch-sized controls on mobile. Click an image to open the in-app lightbox rather than a new tab. It shows the full image with its original proportions and supports previous/next buttons, left/right arrow keys, thumbnail selection, Escape/backdrop/close, optional prompt details and download. Browsing wraps within the filtered results captured when opening; live SSE additions do not change that session's order. A single result disables previous/next. Focus is trapped in the dialog and restored to the clicked image on close; navigation away releases the overlay. Image loading errors remain closable and do not send generation requests.

The UI supports English and Simplified Chinese. On first visit, the browser's primary system language selects Chinese for `zh` variants and English otherwise. Use the header language selector to switch immediately; a manual choice is saved in this browser's local storage and takes precedence on later visits. Switching preserves unsaved form contents. If browser storage is blocked, switching still works for the current page. User prompts and raw provider/server errors retain their original language.

### Architecture and navigation

Backend responsibilities now live in real `Domain`, `Application`, `Infrastructure`, `Worker` and `Api` projects. `Program.cs` composes the app; endpoint modules handle HTTP, application services handle planning/job commands, and EF/provider adapters live in Infrastructure. Existing SQLite migrations retain their identities.

Angular uses a lazy workspace route, NgRx Signal Store, a typed Angular HttpClient/SSE service, and separate planner/editor/queue/gallery components. Store state is read-only to components; prompt edits are immutable commands. See [architecture](docs/architecture.md) for the dependency map and file guide.

### Configuration and real OpenAI calls

ASP.NET Core configuration uses `Engine__...` environment variables. `.env.example` documents keys; the application does **not** automatically load `.env` files. Set variables in the API terminal, or use the ignored `src/backend/ImageFlow.Api/appsettings.Local.json` for local configuration. The API explicitly loads this file; environment variables and command-line arguments override it. `Engine:CredentialEnvironmentVariable` identifies the environment secret for this profile (default `OPENAI_API_KEY`); its value takes precedence over secure local `Engine:ApiKey`. Compatible gateways must use a separate explicitly named variable. Local settings are excluded from build and publish output.

```powershell
$env:OPENAI_API_KEY = '<your key>'
$env:Engine__Provider = 'OpenAI'
$env:Engine__PromptModel = 'gpt-6-luna'
$env:Engine__ImageModel = 'gpt-image-2.6-flare'
$env:Engine__ImageSize = '1024x1024'
$env:Engine__ImageQuality = 'medium'
$env:Engine__ImageComplexity = 'high'
$env:Engine__OutputFormat = 'png'
$env:Engine__ProviderProfile = 'openai'
$env:Engine__CredentialEnvironmentVariable = 'OPENAI_API_KEY'
$env:Engine__MaxConcurrency = '2'
$env:Engine__MaxAttempts = '3'
dotnet run --project src/backend/ImageFlow.Api --launch-profile http
```

Model capabilities are centralized in `ModelCatalog`. Official planning supports `gpt-6-luna` Responses JSON Schema. Official PNG generation supports Flare and Sunburst in both GPT-Image-2.6 (default: `gpt-image-2.6-flare`) and GPT-Image-2.5 (`gpt-image-2.5-flare`, `gpt-image-2.5-sunburst`). Quality is explicitly `low`, `medium` (default), `high`, `xhigh`, or `max`; complexity for 2.6 is `low`, `medium`, or `high` (default). For 2.5, choose `none`: the adapter omits the unsupported complexity parameter. Sizes are explicit WIDTHxHEIGHT, multiples of 16 on each edge, edges at most 3840, aspect ratio at most 3:1, total pixels 655,360–8,294,400. `auto` and non-PNG output are not implemented. Old model names have no replacement aliases. Account access is validated by OpenAI on explicit requests. API keys are read from the environment or ignored local configuration, never sent to Angular or persisted in SQLite. Provider/credential and allowed-capability configuration remains server-side and takes effect after restart. The header **Settings** dialog saves image model, resolution/aspect ratio, quality, model-specific complexity, concurrency and the per-request USD estimate to SQLite immediately. Generation settings apply to new jobs; existing jobs keep their snapshots. Saved selections override startup image defaults after restart. Custom dimensions are validated server-side; 2.5 resolutions above 2560×1440 are experimental. Only PNG output is implemented. `Engine__MaxConcurrency` seeds a new database only; saved SQLite settings take precedence on subsequent starts.

Official references: [Angular release policy](https://angular.dev/reference/releases), [OpenAI Responses API](https://developers.openai.com/api/reference/resources/responses/methods/create), [OpenAI Images API](https://developers.openai.com/api/reference/resources/images/methods/generate).

### Explicit third-party compatible service

The official OpenAI provider remains available. To use an OpenAI-compatible gateway, explicitly set `Engine:Provider` to `OpenAICompatible` and configure `Engine:BaseUrl`. Example **without credentials**:

```json
{
  "Engine": {
    "Provider": "OpenAICompatible",
    "ProviderProfile": "my-gateway-v1",
    "BaseUrl": "https://your-provider.example/api/native/v1/",
    "CredentialEnvironmentVariable": "IMAGEFLOW_GATEWAY_API_KEY",
    "PromptModel": "gpt-6-luna",
    "ImageModel": "gpt-image-2.6-flare",
    "ImageSize": "1024x1024",
    "ImageQuality": "medium",
    "ImageComplexity": "high",
    "OutputFormat": "png",
    "CompatibleCapabilities": {
      "PromptModels": ["gpt-6-luna"],
      "ImageModels": ["gpt-image-2.6-flare"],
      "Sizes": ["1024x1024"],
      "Qualities": ["medium"],
      "Complexities": ["high"],
      "Formats": ["png"]
    }
  }
}
```

Save this only as `src/backend/ImageFlow.Api/appsettings.Local.json` (already ignored). Set `IMAGEFLOW_GATEWAY_API_KEY` in the API process environment. Declare only options your gateway actually supports; the example does not verify any gateway. The configured service receives prompts and credentials for its own endpoint. Automatic redirects are disabled. Compatible capabilities are explicitly declared for the Responses JSON Schema / Images base64 PNG adapter, including size, quality and complexity. Official model lifecycles are not inherited by a gateway; advertising a model in `/models` alone is not treated as proof of capability. Override `Engine__Provider=Mock` to return to free previews without removing your local settings.

Historical result for the old adapter/models only (not validation of 2.6 or Luna): on 2026-11-19, the user-supplied replacement credential was verified against the supplied compatible service: model listing 200, text response 200, and one .NET API plan → persisted job → PNG flow Completed with one image attempt. Returned image usage was 1,399 total tokens, not a billed monetary cost. Credentials and full live results are not committed; local results are under `.cache/live-provider/`.

Re-run only when paid use is explicitly intended:

```powershell
dotnet build
python scripts/test-provider.py --allow-paid
```

This runs at most one persisted plan and one image, with a single allowed image attempt and no automatic resend. It launches a temporary API on localhost:5084 and writes SQLite, PNG, logs and a credential-free report under `.cache/`. In a restricted Windows environment, run it from a normal local terminal if the sandbox's Windows TLS stack cannot acquire credentials. Default backend, Store and browser tests always use Mock/intercepted providers.

### Queue guarantees and limits

Prompts are committed before enqueueing. A plan can create one job; repeating `POST /jobs` returns that job. Queueing freezes prompt editing and snapshots each prompt into its task. To generate another collection, create another plan.

Pause and cancel stop new dispatches. Already-sent requests are allowed to finish and retain their results; cancellation cannot undo provider charges. Pause leaves pending work in place; resume dispatches it. On restart, Pending and RetryWaiting work continues, while Running tasks and attempts become **Unknown**. Unknown/failed jobs become NeedsAttention, with no automatic resend. Use the manual task review workflow below before authorizing any replacement request; there is no claim of exactly-once remote execution.

Only explicit HTTP 429 rejections retry automatically (bounded attempts, exponential backoff, honoring the longer Retry-After delta/date). Network interruption, timeout, 408, 5xx or an output-write failure are uncertain and do not retry automatically. Definitive provider rejections fail. Files are written before completion is committed; a crash between those operations may leave an orphan image for manual reconciliation. No remote call is enclosed in a long SQLite transaction.

Finite plans contain 1–20 prompts. Continuous jobs cycle the saved, immutable prompts and require **both** `maxImages` (1–1000) and a positive `budgetUsd`. There are no repeated text-planning calls. The scheduler creates tasks lazily and stops when either cap is reached; pause/resume/cancel remain available. A plan still creates at most one job.

Set a positive **Estimated USD per image request** in the header **Settings** dialog before enabling continuous mode. Zero means no estimate is configured and continuous mode is rejected. Values accept up to six decimal places. Each job snapshots this estimate, provider/profile/endpoint/credential reference, adapter version, model/size/quality/complexity/format, attempt limit, image-count limit and budget at creation. Secret values are never persisted. After generation settings change, review and save the estimate again before creating new jobs. Existing jobs retain their old estimates. Later price edits affect new jobs only. Requests use the persisted job snapshot rather than global image defaults. Changing defaults does not remap queued jobs. An unavailable profile/endpoint/credential reference/adapter/capability stops work with NeedsAttention before sending. Rotating a secret behind the same reference is allowed.

Before every image attempt, the same SQLite commit stores the Running task, attempt and estimated USD reservation. Completed and Unknown requests retain their reservation; explicit rejections (including 429) release it, and a retry must reserve again. All outstanding reservations count toward the per-job estimate cap, so simultaneous dispatch cannot overrun it. Continuous Unknown/Failed results stop further dispatch with NeedsAttention. Already-sent calls may finish after a stop and keep their results/reservations. Restart does not reset budgets or quantity counts.

The UI reports **estimated exposure**, including outstanding and uncertain attempts, separately from raw measured provider usage. These are user-supplied estimates, **not actual billed charges or a guarantee of the provider's bill**. The cap applies only to image requests; the explicit planning call before job creation is outside it. Choose estimates appropriate to your provider/model/options and use provider-side billing limits if an actual spending ceiling is required. No pricing is fetched or invented. Old migrated tasks are marked Unpriced and are not retrospectively assigned costs.

Example, after creating a reviewed plan (the numbers below are only test estimates):

```powershell
Invoke-RestMethod http://localhost:5080/api/v1/settings -Method Put -ContentType application/json -Body '{"maxConcurrency":3,"estimatedCostPerImageUsd":0.01}'
Invoke-RestMethod http://localhost:5080/api/v1/jobs -Method Post -ContentType application/json -Body (@{planId=$plan.id;mode='Continuous';maxImages=10;budgetUsd=0.025} | ConvertTo-Json)
```

With this test estimate, at most two images can be dispatched before `BudgetLimit`. A larger estimate budget stops at `QuantityLimit` instead. Terminal limit stops cannot be resumed into an unbounded run. Finite jobs may also supply `budgetUsd`; unsent work is cancelled on budget exhaustion.

Remaining work includes priorities/intervals, text-planning usage history, provider-price-based estimates and billing reconciliation. Planning is synchronous: an interrupted planning response may incur usage without a saved plan; it is never automatically retried.

Local development only: there is no authentication. Keep the service bound to localhost; add authentication and deployment hardening before exposing it to other machines.

## Manual Unknown reconciliation

Expand a task in the queue to inspect its immutable prompt, task/attempt IDs, start/end timestamps, provider/model, provider request ID when available, errors, next automatic retry deadline, measured usage and estimated reservation disposition. The history keeps original Unknown outcomes even after a manual decision.

1. Check the provider's request/output history **and billing records**. The app does not verify these records for you. Wait until all in-flight requests in the same job settle.
2. Record evidence and explicitly confirm one conclusion:
   - `Generated`: mark the task Completed, retain its estimate, and never resend it. This does not import a remote image or manufacture a local image; retrieve missing output from the provider separately.
   - `NotGeneratedNotCharged`: only after confirming both conditions, release that attempt's **estimate**, move the task to Paused and keep the job paused. This is not a billing refund.
   - `Abandon`: cancel this task while retaining uncertain exposure; never resend it.
3. For a confirmed ungenerated/uncharged task, separately select **Authorize reviewed retry** and acknowledge a new potentially charged request. This changes only that task to Pending and records the authorization time. The job stays paused.
4. Resolve other Unknown tasks and authorize any reviewed Paused tasks, then explicitly Resume the job. Existing quantity limits, budget reservations, snapshotted attempt limit and execution-profile capability checks still apply. Cancelled jobs cannot be revived.

Review and retry commands bind to the latest attempt ID. Stale/duplicate submissions return 409; a unique review-per-attempt index and shared queue mutation gate prevent duplicate estimate releases or authorizations. Evidence and review/authorization timestamps persist in SQLite across restart. Conclusions are recorded once; the UI does not offer a force-retry or an override for an unresolved Unknown outcome. Resuming never retries the historical Unknown attempt automatically.

This is a local operator audit trail, not authenticated reviewer identity (authentication remains a deployment prerequisite). Do not paste credentials into evidence. Original prompts, usage and attempt errors remain historical records; review notes do not replace them.

## REST API

All application endpoints use `/api/v1`:

| Method | Path | Purpose |
| --- | --- | --- |
| POST / GET | `/plans` | Plan prompts (`{"theme":"coast","count":3}`) / list plans |
| GET | `/plans/{id}` | Read persisted plan |
| PUT | `/prompts/{id}` | Edit unqueued prompt (`{"text":"..."}`) |
| POST / GET | `/jobs` | Enqueue (`{"planId":"...","mode":"Finite"}` or bounded Continuous options) / list jobs and attempts |
| GET | `/jobs/{id}` | Job details |
| POST | `/jobs/{id}/pause`, `/resume`, `/cancel` | Control dispatch |
| GET | `/images`, `/images/{taskId}` | Image provenance / file |
| GET | `/tasks/{id}` | Task details, attempts and manual reviews |
| POST | `/tasks/{id}/reviews` | Record `{attemptId,resolution,evidence,confirmed:true}` without sending a request |
| POST | `/tasks/{id}/retry` | Authorize `{attemptId,confirmed:true}` after a qualifying review; job stays paused |
| GET | `/usage` | Image attempt history and raw measured usage |
| POST | `/plans/bulk-delete`, `/jobs/bulk-delete`, `/images/bulk-delete` | Confirmed, atomic batch deletion (`{"ids":["..."],"confirmed":true}`) |
| DELETE | `/plans/{id}?confirmed=true` | Delete one plan and its jobs/images/history |
| DELETE | `/jobs/{id}?confirmed=true` | Delete one job and its images/history; keep its plan |
| DELETE | `/images/{taskId}?confirmed=true` | Remove one image; retain task/usage/history |
| GET | `/jobs/{id}/images.zip` | Download all currently saved images of one collection |
| POST | `/workspace/clear` | Permanently clear workspace data (`{"confirmed":true}`); retain engine settings |
| GET / PUT | `/settings` | Read effective configuration / persist `maxConcurrency` and `estimatedCostPerImageUsd` |
| GET | `/events` | SSE `jobs` snapshot each second; reconnect gets current state |

Example:

```powershell
$plan = Invoke-RestMethod http://localhost:5080/api/v1/plans -Method Post -ContentType application/json -Body '{"theme":"quiet coast","count":2}'
Invoke-RestMethod http://localhost:5080/api/v1/jobs -Method Post -ContentType application/json -Body (@{planId=$plan.id} | ConvertTo-Json)
```

### Browser end-to-end test

```powershell
cd src/frontend/imageflow-web
npx playwright install chromium
npm run test:e2e
```

Playwright launches isolated Mock API/Angular servers, creates a plan, edits a prompt, queues it, waits for images and verifies refresh persistence. Test databases/screenshots live under `.cache/`. Alternatively set `PLAYWRIGHT_CHROMIUM_EXECUTABLE_PATH` to an installed Chrome executable. Stop existing servers on ports 5080/4200 first. If your Windows sandbox prevents Playwright from shutting down spawned server trees, start the API (with a fresh Mock data directory) and Angular manually, set `IMAGEFLOW_E2E_EXTERNAL=1`, and run the same test. The verified sandbox browser run used this external-server mode.

### Single-process static hosting

```powershell
npm run build --prefix src/frontend/imageflow-web
New-Item -ItemType Directory -Force src/backend/ImageFlow.Api/wwwroot
Copy-Item src/frontend/imageflow-web/dist/imageflow-web/browser/* src/backend/ImageFlow.Api/wwwroot -Recurse -Force
dotnet publish src/backend/ImageFlow.Api -c Release -o .cache/publish
cd .cache/publish
dotnet ImageFlow.Api.dll --urls http://localhost:5080
```

Run the published app from its publish directory as above; set an absolute `Engine__DataDirectory` for a stable production data location. Static assets are included at publish time. Do not commit copied build output.

### Model/configuration upgrade

See [model upgrade and execution guarantees](docs/model-upgrade.md) before restarting with existing data or local settings. Old incomplete jobs are retained for review and cannot execute. No paid API call was made for the upgrade.

### Database migrations

```powershell
dotnet tool restore
dotnet ef migrations add YourChange --project src/backend/ImageFlow.Infrastructure --startup-project src/backend/ImageFlow.Api
```

Migrations are committed; startup runs `MigrateAsync`. Tests use isolated real SQLite files, not EF's in-memory provider. The backend test suite covers API flow, validation, idempotency, live concurrency changes, persisted settings, both continuous caps, concurrent reservations, rejection/refund/retry, pause/cancel, restart recovery with retained exposure, historical migration, SSE and intercepted OpenAI contracts. Store and browser tests cover setting persistence, continuous options, estimate stops and error recovery.

### Windows sandbox cache/TLS workaround

If your execution environment blocks the default user cache paths:

```powershell
$env:DOTNET_CLI_HOME = "$PWD/.cache/dotnet"
$env:NUGET_PACKAGES = "$PWD/.cache/nuget"
$env:NUGET_HTTP_CACHE_PATH = "$PWD/.cache/http"
$env:npm_config_cache = "$PWD/.cache/npm"
```

In the Codex Windows sandbox, .NET's TLS stack returned `SEC_E_NO_CREDENTIALS`. `scripts/nuget-proxy.py` is an optional localhost-only development bridge using Python's verified HTTPS connection to NuGet. Run it in a separate terminal, then restore using a temporary config pointing at `http://127.0.0.1:8767/https/api.nuget.org/v3/index.json` with `allowInsecureConnections="true"`. The bridge omits repository-signature discovery because NuGet requires that resource to use HTTPS; do not use this workaround as your normal package-source configuration. Standard setup above uses official NuGet HTTPS directly.

See [roadmap](docs/ROADMAP.md) and [architecture](docs/architecture.md) for implementation status and next steps.

### Image settings and compatible gateways

Settings returns `imageCapabilities` from the configured provider profile. `PUT /api/v1/settings` accepts optional `imageModel`, `imageSize` (`WIDTHxHEIGHT`), `imageQuality`, and `imageComplexity`, along with the existing concurrency and estimate fields. Omitted fields retain the current selections; invalid combinations reject the entire update. Save the reviewed estimate with the selected configuration.

For compatible services, explicitly add the model IDs/options your gateway supports to `CompatibleCapabilities` in ignored local configuration. Set `CustomDimensions: true` only when the gateway accepts the documented dimension constraints. Declare `none` in `Complexities` for 2.5; it means the request omits complexity, while 2.6 uses declared low/medium/high options. The UI provides square, landscape/portrait, 16:9/9:16 and higher-resolution presets when custom dimensions are enabled. Listing a model on `/models` does not establish its parameter support; configured gateway capabilities are operator declarations, not paid validation. Startup never probes image generation.

### Central deletion management

Use **Manage deletion** in the shared header from any page. The previous **Clear workspace** entry and deletion/multi-select controls in Prompt management, Queue management and Collection library have been removed. Deletion is organized by saved prompt plan, the root of its queue job and collection.

1. Choose one or more prompt plans in the dialog. Search by theme or plan ID, select all current results, or clear the selection. Each plan card shows its creation time in the browser’s local time zone, status, up to three clickable image previews, associated prompt/job/image counts and a secondary short reference ID. Plans sort newest first; same-name plans created in the same minute show seconds. A missing timestamp is labeled rather than invented. Cards without images show the first prompt excerpt, and all cards offer separately expandable prompts. Previews do not toggle selection. The confirmation step repeats these identity cards and the affected counts. Selection persists across dialog filters and is reset when reopening the dialog.
2. Select **Review deletion**. The second step shows the selected plan count, names/IDs and associated job/image counts. All jobs, images, measured usage and review history belonging to the selected plans will be deleted. Other plans, engine settings and unrelated drafts/filters remain.
3. Choose **Permanently delete** on the review step to confirm. There is no additional acknowledgement checkbox. **Back to selection** allows changes; Cancel, Escape and backdrop dismissal send no deletion request. The dialog cannot close while a submitted deletion is pending.

Running image requests block confirmation and are checked again by the server under the dispatch gate. Removed/stale selections cannot be silently reduced into a partial batch. The existing atomic `POST /api/v1/plans/bulk-delete` API handles 1–1000 selected plans with `{"ids":["<guid>"],"confirmed":true}`. Every selected metadata deletion and its durable pending-file cleanup commit in one SQLite transaction; locked files are retried automatically without provider calls. The dialog keeps records and selection when the server rejects deletion. A successful deletion reconciles page lists and removes deleted plan/job URL filters. No deletion reverses provider charges; export needed images or audit records before confirming.

The public single-item, job/image batch and full-workspace maintenance APIs remain available for programmatic callers, with their existing confirmation, in-flight and scoped-deletion guarantees. They are not exposed as additional UI deletion paths. Image-file cleanup remains durable across restart and restricted to ordinary files in configured image storage.

### Compact queue details

Each queue card starts collapsed, showing only its plan name, short job ID, status and completion/progress indicator. Activate the summary with a click, Enter or Space to expand it. Expanded content includes generation mode, estimated exposure, stop reason, plan/gallery/download links, pause/resume/cancel controls and individual request summaries. Individual request details remain separately expandable for attempts, usage and manual Unknown review. Collapsing a card unmounts its detailed content; it never pauses, resumes or retries generation. Expanded state survives live job updates and language switching on the current page. Navigation/reload starts with compact cards again.

### Download a collection

Select a **Collection** in the library and choose **Download collection ZIP**. Expanded queue cards also provide this link. The archive includes every currently saved output for that job regardless of the UI search filter; it excludes other jobs and still-in-flight outputs. Entry names use an index and task ID, preserving original PNG/SVG bytes. No planning or generation API is called. Empty/missing collections return 404; missing/unreadable files return 409 instead of a misleading partial archive. Temporary ZIP files are disk-backed and deleted when the response stream closes. Native downloads can be handled by the user's download-manager integration.

Browser fixtures cover the single shared deletion entry, selection/search, two-step counts and confirmation, cancel/back, running/stale guards, scoped cascades, rejection, compact/expanded queue, keyboard control, language switching and mobile layout. All destructive tests use isolated/intercepted data; they never delete the live workspace.

Deletion-card timestamps come from the existing persisted `Plan.CreatedAt` field; there is no data migration. UTC timestamps without a zone suffix (SQLite DateTime round-tripping) are interpreted as domain UTC before local display. Full image previews use the existing lightbox and make no generation requests. Broken thumbnails show a fallback while preserving the recorded image count; running plans explicitly say to wait before deletion.

The header separates **Concurrency limit** (the persisted setting) from **Generating now** (the count of image tasks currently Running across all jobs, refreshed through SSE). Pending, retry-waiting, completed and unknown tasks are excluded; already-sent requests still count even if their parent job is paused or cancelled. The Live badge describes the browser/backend update connection, not provider activity.

Image settings includes 4K landscape **3840×2160** and portrait **2160×3840** presets when the configured provider allows custom dimensions. For GPT-Image-2.5, preset resolutions above 2560×1440 total pixels (including 2048×2048) are labeled **Experimental**. Users can select and save them directly without an extra confirmation step; normal dimension validation and configured provider capabilities still apply. These presets do not establish gateway support or trigger a paid probe.


## Windows packages

Install the x64 ASP.NET Core Runtime 10. After installing ImageFlow, launch it from the Start menu. For the portable ZIP, extract all files and double-click `ImageFlow.Api.exe`. Double-click the tray icon to reopen the workspace or right-click it to exit. ImageFlow opens `http://127.0.0.1:5090/` in the default browser and stores data under `%LOCALAPPDATA%\ImageFlow\data`.

To build both packages after installing frontend dependencies, run `./packaging/relaxpack/Build-WindowsPackage.ps1 -ToolsDirectory E:/RelaxPack/out/tools-win-x64 -Version 1.0.0` with a published RelaxPack x64 tools bundle. The script verifies the external runtime prerequisite, assembles the Angular assets, and produces the installer, portable ZIP, and checksum report under `output/`.
