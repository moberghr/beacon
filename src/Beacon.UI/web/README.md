# Beacon web app

React 19, TypeScript, Vite and Tailwind CSS 4. This is the whole Beacon UI.

The source lives here (`src/Beacon.UI/web`). It builds into `src/Beacon.UI/wwwroot/beacon` and ships in the
`Beacon.UI` Razor Class Library (NuGet `Moberg.Beacon.UI`), which serves it under **`/beacon`**. `BrowserRouter`
uses `basename="/beacon"` and Vite builds with `base: '/beacon/'`, so in-app links are written without the prefix:
`/projects`, not `/beacon/projects`.

## Requirements

- Node 26 and npm 11.20 (`.node-version` at the repository root, `engines` in `package.json`). `package-lock.json`
  was written by npm 11.20.0, which CI and the release build pin.
- The .NET 10 SDK, for the backend and for codegen.

Run the npm commands below from `src/Beacon.UI/web`. Run the `dotnet` commands from the repository root.

## Dev loop

```bash
# Terminal 1, repository root: the sample host on https://localhost:7187
dotnet run --project src/Beacon.SampleProject --launch-profile https

# Terminal 2, src/Beacon.UI/web
npm install
npm run dev
# → http://localhost:5173/beacon/
```

Vite proxies `/beacon/api` (including the SignalR hub at `/beacon/api/hub`) and `/beacon/mcp` to
`https://localhost:7187`. Set `BEACON_BACKEND_URL` to point it elsewhere. Cookies pass through the proxy, so
signing in through http://localhost:5173/beacon/ authenticates the app.

### Without a backend

```bash
npm run dev:mock
```

Runs the UI against in-browser MSW fixtures from `src/mocks/` (`VITE_MOCK_API=1`). The script sets the variable
inline, so it needs a POSIX shell. The documentation screenshots are taken in this mode.

## Production build

```bash
npm run build   # tsc -b && vite build → ../wwwroot/beacon
```

`dotnet build src/Beacon.UI -c Release`, or a Release build of anything that references it, runs `npm ci` (when
`node_modules` is missing) and `npm run build` for you. In Debug the React build is skipped unless you pass
`-p:BuildReactInDebug=true`.

## TypeScript codegen

The backend's OpenAPI document (`/openapi/v1.json`) is the contract. Its copy in the repository is `openapi.json`, and
`src/api/generated/beacon-api.ts` (the types and enums `beaconApi()` is checked against) is generated from that copy:

```bash
# After an API change, from the repository root, with a PostgreSQL the test host can use:
BEACON_TEST_CONNECTION_STRING='…' BEACON_RECORD_OPENAPI=1 \
  dotnet test src/Beacon.Tests --framework net10.0 --filter "FullyQualifiedName~OpenApiSnapshotTests"

# Then, from src/Beacon.UI/web:
npm run codegen
```

Commit both files. `OpenApiSnapshotTests` fails while `openapi.json` differs from the document the API serves, and CI
fails while the generated file differs from what `npm run codegen` writes. No running backend is needed to generate.
The generator (`openapi-typescript`) lives in `tools/codegen` with its own lock file, because it needs TypeScript 5 and
the app compiles with TypeScript 7.

## Tests

```bash
npm run test         # vitest run
npm run lint         # oxlint with type-aware rules (.oxlintrc.json); CI fails on any finding
npm run test:watch   # vitest in watch mode
npm run test:e2e     # Playwright on Chromium, against the mock API (starts `npm run dev:mock` on port 5273)
```

Vitest, React Testing Library and MSW. Tests sit next to the code they test.

The browser tests in `e2e/` cover what jsdom cannot: native modal dialogs (focus, Escape, backdrop, the picker list and
toasts above a dialog), layout at three widths, and axe checks (WCAG A and AA, serious and critical findings) in both
themes. Install the browser once with `npx playwright install chromium`. Stop a running `npm run dev` first: Vite
refuses a second dev process for the same project. CI runs them on every pull request.

Status colours as text (`text-ok`, `text-warn`, `text-crit`, `text-info`) are darker than the same colour as a fill
(`bg-ok`, a dot, a bar), so they keep 4.5:1 on a card and on their own tint; a white label sits on `bg-crit-solid`.

## Where things live

- `src/components/beacon/`: the Beacon design-system primitives (`Button`, `Card`, `Pill`, `KPI`, `Banner`,
  `Modal`, `Input`/`Field`, `Seg`, `Kbd`, `PageHeader`, `BeaconHero`). Use these instead of hand-rolled chrome.
- `src/index.css`: the Tailwind configuration (`@theme`; there is no `tailwind.config`) and the CSS variables under
  `:root` that it maps onto semantic names (`bg-brand-500`, `bg-surface`, `text-text-muted`, `bg-ok-bg`, …), plus
  the `@layer components` helpers. Tailwind 4 needs Chrome 111, Safari 16.4 or Firefox 128. Dark theme via
  `document.documentElement.dataset.theme = 'dark'`.
- `src/routes/<area>/`: one folder per page area, with its `queries.ts` next to the components.
- `src/lib/api.ts`, `src/lib/csrf.ts`: the fetch wrapper (cookies and the antiforgery header).
- `src/auth/useAuth.ts`: the React Query hook for the current user (`/beacon/api/auth/me`).
- `src/api/client.ts`: `beaconApi()`, the typed client (`openapi-fetch`) over the same fetch wrapper.
- `src/api/generated/`: the generated types. Do not edit.
- `src/mocks/`: MSW handlers for `dev:mock` and the tests.

Icons come from `lucide-react`.
