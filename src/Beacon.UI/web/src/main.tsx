import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import { QueryClientProvider } from '@tanstack/react-query';
import App from './App';
import { createQueryClient } from './lib/queryClient';
import { prefetchRouteChunk } from './routeChunks';
import { applyTheme, storedTheme } from './lib/theme';
import { applyDensity } from './lib/useDensity';
import './index.css';

// Before the first render, so a stored dark choice never paints light. A module, not an inline script (script-src 'self').
applyTheme(storedTheme());
applyDensity();

const queryClient = createQueryClient();

// Fetch the page chunk now, in parallel with the /auth/me request that decides whether it renders.
prefetchRouteChunk(window.location.pathname);

/**
 * Opt-in mocked-API dev mode (`npm run dev:mock`). The `import.meta.env.DEV`
 * guard is statically false in production builds, so the dynamic import of
 * src/mocks/* is dead code there and never reaches the prod bundle.
 */
async function enableMocking(): Promise<void> {
  if (!import.meta.env.DEV || import.meta.env.VITE_MOCK_API !== '1') {
    return;
  }
  const { worker } = await import('./mocks/browser');
  // The app is served under /beacon/ (vite `base`), and so is public/mockServiceWorker.js.
  await worker.start({
    onUnhandledFrame: 'bypass',
    serviceWorker: { url: `${import.meta.env.BASE_URL}mockServiceWorker.js` },
  });
}

void enableMocking().then(() => {
  createRoot(document.getElementById('root')!).render(
    <StrictMode>
      <QueryClientProvider client={queryClient}>
        <App />
      </QueryClientProvider>
    </StrictMode>,
  );
});
