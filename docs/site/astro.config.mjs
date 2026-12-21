// @ts-check
import { defineConfig } from 'astro/config';
import starlight from '@astrojs/starlight';
import mermaid from 'astro-mermaid';
import { unified } from '@astrojs/markdown-remark';
import { MOVED, sidebar } from './src/sidebar.mjs';
import { rehypeTables } from './src/lib/rehype-tables.mjs';

const BASE = '/beacon';

// Starlight base-prefixes sidebar/nav links and Astro-imported assets, but it does
// NOT prefix root-relative links/images written in Markdown body content. This tiny
// rehype plugin prefixes the base to those so content pages can use clean paths
// like /features/x/ and /img/screenshots/x.png without 404ing on the project site.
function rehypeBasePaths() {
  return (/** @type {any} */ tree) => {
    /** @param {any} node */
    const walk = (node) => {
      if (node.type === 'element' && node.properties) {
        for (const attr of ['href', 'src']) {
          const v = node.properties[attr];
          if (
            typeof v === 'string' &&
            v.startsWith('/') &&
            !v.startsWith('//') &&
            v !== BASE &&
            !v.startsWith(BASE + '/')
          ) {
            node.properties[attr] = BASE + v;
          }
        }
      }
      if (node.children) node.children.forEach(walk);
    };
    walk(tree);
  };
}

// Beacon documentation: Astro + Starlight, Moberg house brand (blue #430cda).
// Deployed to GitHub Pages at https://moberghr.github.io/beacon/
export default defineConfig({
  site: 'https://moberghr.github.io',
  base: BASE,
  trailingSlash: 'ignore',
  // Pages that moved when MCP and Security became their own sections keep their old URLs working.
  redirects: Object.fromEntries(Object.entries(MOVED).map(([from, to]) => [`/${from}`, `${BASE}/${to}/`])),
  markdown: {
    processor: unified({ rehypePlugins: [rehypeBasePaths, rehypeTables] }),
  },
  integrations: [
    // astro-mermaid must precede Starlight so its rehype step runs on doc content.
    mermaid({
      theme: 'neutral',
      autoTheme: true,
    }),
    starlight({
      title: 'Beacon',
      description:
        'Database monitoring, alerting and data movement for .NET, with a governed MCP server for AI assistants.',
      logo: {
        light: './src/assets/beacon-logo.svg',
        dark: './src/assets/beacon-logo-dark.svg',
        replacesTitle: true,
      },
      favicon: '/favicon.svg',
      customCss: ['./src/styles/moberg.css', './src/styles/docs.css'],
      // Each page sees the sidebar of its own section; previous/next skip the Explore showcase pages.
      routeMiddleware: './src/route-middleware.ts',
      // Code blocks are dark terminal panels in both themes, like the landing page's terminals.
      expressiveCode: {
        themes: ['github-dark-default'],
        useStarlightDarkModeSwitch: false,
        useStarlightUiThemeColors: false,
        styleOverrides: {
          borderRadius: '12px',
          borderColor: '#1f2532',
          codeBackground: '#0e1218',
          codeFontFamily: "'JetBrains Mono', 'SF Mono', Consolas, 'Liberation Mono', monospace",
          codeFontSize: '0.84rem',
          codeLineHeight: '1.7',
          codePaddingBlock: '1rem',
          codePaddingInline: '1.15rem',
          uiFontFamily: "'Helvetica Neue', -apple-system, BlinkMacSystemFont, 'Segoe UI', Roboto, Arial, sans-serif",
          frames: {
            editorBackground: '#0e1218',
            terminalBackground: '#0e1218',
            editorTabBarBackground: '#0a0d12',
            editorActiveTabBackground: '#0e1218',
            editorActiveTabIndicatorTopColor: '#7657ff',
            editorTabBarBorderBottomColor: '#1f2532',
            terminalTitlebarBackground: '#0a0d12',
            terminalTitlebarBorderBottomColor: '#1f2532',
            frameBoxShadowCssValue: '0 10px 30px -14px rgba(14, 10, 50, 0.45)',
            inlineButtonBorder: 'rgba(255, 255, 255, 0.16)',
            inlineButtonForeground: '#c9d1e0',
          },
        },
      },
      social: [
        { icon: 'github', label: 'GitHub', href: 'https://github.com/moberghr/beacon' },
      ],
      editLink: {
        baseUrl: 'https://github.com/moberghr/beacon/edit/main/docs/site/',
      },
      components: {
        // Append the Moberg attribution beneath the default doc footer.
        Footer: './src/components/DocFooter.astro',
        // Light by default, dark only by choice (Moberg brand); never follows the OS.
        ThemeProvider: './src/components/overrides/ThemeProvider.astro',
        ThemeSelect: './src/components/overrides/ThemeSelect.astro',
        // "Copy as Markdown" / "View .md" beneath every page title.
        PageTitle: './src/components/overrides/PageTitle.astro',
        // Top navigation bar on every page (the landing and Explore pages have no sidebar).
        Header: './src/components/overrides/Header.astro',
        // The section switcher above the (section-scoped) sidebar.
        Sidebar: './src/components/overrides/Sidebar.astro',
        // Previous/next as cards naming the section of the page they lead to.
        Pagination: './src/components/overrides/Pagination.astro',
      },
      head: [
        {
          tag: 'meta',
          attrs: { property: 'og:image', content: 'https://moberghr.github.io/beacon/img/screenshots/home-dark.png' },
        },
        {
          tag: 'meta',
          attrs: { name: 'twitter:card', content: 'summary_large_image' },
        },
      ],
      sidebar,
    }),
  ],
});
