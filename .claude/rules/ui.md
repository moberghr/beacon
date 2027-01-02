---
paths:
  - "src/Beacon.UI/**"
---

# UI

> §9.1, §9.2, §9.3, §9.6 — the React app. Loads when you open anything under `src/Beacon.UI/`.
> Requirements, the dev loop, running without a backend, tests and the folder layout: `src/Beacon.UI/web/README.md`.

§9.1 **NEVER generate fake / seed / demo data in UI pages.** Pages start empty and populate from real data sources. This applies to dashboards, tables, charts, gauge widgets — everything.

§9.2 **React + Vite + Tailwind is the UI stack.** Blazor / MudBlazor were removed in the Phase 3 cutover.
- The React app lives at `src/Beacon.UI/web/`, builds into `src/Beacon.UI/wwwroot/beacon/`, and is served under `/beacon` by Kestrel via the `Beacon.UI` Razor Class Library (`base: '/beacon/'` in `vite.config.ts`).
- Tailwind CSS v4 (the `@tailwindcss/vite` plugin, configured in CSS: there is no `tailwind.config`) drives the Beacon design system primitives in `src/components/beacon/`; the `@theme` blocks in `src/index.css` map semantic names (`bg-brand-500`, `bg-surface`, `text-text-muted`, `bg-ok-bg`, …) onto CSS variables defined in the same file's `:root`, and hold Beacon's own radius, shadow, type and breakpoint scales (`rounded-sm` is 6px here, not Tailwind's default).
- The `hidden` attribute always hides: no utility shows such an element.
- Helper classes (`.mono`, `.subtle`, `.kbd`, `.tok-prm`, `.tok-ref`) live in the same file's `@layer components`.
- Use Beacon primitives (`Button`, `Card`, `Pill`, `KPI/KPIGrid`, `Banner`, `Input/Field`, `Seg`, `Kbd`, `Skeleton/SkeletonLines`, `PageHeader`) instead of hand-rolling chrome;
- a dialog is `src/components/ui/Dialog.tsx`, a table `DataTable` (a native `<table>` takes its classes from `src/components/data/tableStyles.ts`);
- icons come from `lucide-react`.
- Every page starts with `PageHeader` (`icon`, `title`, `parent`, `count`, `description`, `status`, `actions`) inside `flex flex-col gap-5 p-7`.
- House style: sentence case (no uppercase tracked labels, no line above a title), `mono` only for code, SQL, ids and cron, a `Skeleton` while loading (never the text "Loading…"), no decorative motion.
- Navigation is the sidebar only (`src/components/layout/`, items in `nav.ts`, shared with the command palette); `PageHeader` is sticky.
- Browsers: Chrome 111, Safari 16.4, Firefox 128 or newer.
- Theme (light by default, dark, or the system's; `src/lib/theme.ts`) is applied as `document.documentElement.dataset.theme = 'dark'`. Fonts are Geist and Geist Mono, self-hosted.
- `npm run codegen` regenerates the client's types (`openapi-typescript`, used by `openapi-fetch` in `src/api/client.ts`) from `web/openapi.json`, the committed copy of `/openapi/v1.json` that `OpenApiSnapshotTests` keeps equal to the served document. Never edit `src/api/generated/` by hand.

§9.3 **In-app `<Link>` and `navigate()` paths must NOT include the mount prefix** — `BrowserRouter` is mounted at `basename="/beacon"`. Write `/projects`, not `/beacon/projects` or `/app/projects`.

§9.6 _(revised — `Beacon.Web/` was deleted in the Phase 3 cutover; there is no Blazor UI. `src/Beacon.UI/` is the Razor Class Library that ships the built React SPA, see §9.2.)_
