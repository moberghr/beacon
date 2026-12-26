// The app's only navigation: brand, search, grouped pages, the signed-in user and the running build.
import { useEffect, useRef, useState, type KeyboardEvent as ReactKeyboardEvent } from 'react';
import { Link, useLocation, useNavigate } from 'react-router-dom';
import {
  ChevronDown,
  ChevronRight,
  LogOut as IconLogOut,
  Monitor as IconSystem,
  Moon as IconMoon,
  Search as IconSearch,
  Settings as IconCog,
  Sun as IconSun,
  X as IconClose,
} from 'lucide-react';
import { useQueryClient } from '@tanstack/react-query';
import { toast } from 'sonner';
import { cn } from '@/lib/utils';
import { redirectToExternalLogout } from '@/auth/externalLogin';
import { useAccess, useAuth } from '@/auth/useAuth';
import { beaconApi, apiResult } from '@/api/client';
import { BuildBadge } from '@/components/beacon/BuildBadge';
import { useTheme } from '@/lib/useTheme';
import type { Theme } from '@/lib/theme';
import { ABOUT_ITEM, isNavItemActive, useVisibleNav, type NavAttention, type NavItem } from './nav';
import { paletteModifier, useShellMode } from './shell';

/** Sections that start closed; the user's own choice, once made, is kept in localStorage. */
const CLOSED_BY_DEFAULT = ['MCP', 'Admin'];
const SECTIONS_STORAGE_KEY = 'beacon.nav.sections';

function readSectionState(): Record<string, boolean> {
  try {
    const parsed: unknown = JSON.parse(window.localStorage.getItem(SECTIONS_STORAGE_KEY) ?? '{}');
    return parsed && typeof parsed === 'object' ? (parsed as Record<string, boolean>) : {};
  } catch {
    return {};
  }
}

function userInitials(name: string | null | undefined): string {
  if (!name) return '?';
  const parts = name.split(/\s+/).filter(Boolean);
  if (parts.length === 0) return '?';
  if (parts.length === 1) return parts[0].slice(0, 2).toUpperCase();
  return (parts[0][0] + parts[parts.length - 1][0]).toUpperCase();
}

const THEME_ORDER: Theme[] = ['light', 'dark', 'system'];
const THEME_LABEL: Record<Theme, string> = { light: 'Light', dark: 'Dark', system: 'System' };
const THEME_ICON = { light: IconSun, dark: IconMoon, system: IconSystem };

// Text that the icon rail (701px to 1100px) hides; the drawer and the full sidebar show it.
const railHidden = 'rail:max-wide:hidden';

const navItemBase =
  'group/item relative flex items-center gap-2.5 h-8 px-2.5 rounded-sm text-sm text-text-muted ' +
  'hover:bg-surface-2 hover:text-text rail:max-wide:justify-center rail:max-wide:px-0';
const navItemActive = 'bg-brand-50 text-brand-700 font-medium hover:bg-brand-50 hover:text-brand-700 dark:text-brand-300 dark:hover:text-brand-300';

interface SidebarProps {
  /** Opens the command palette; the search button is left out without it. */
  onOpenPalette?: () => void;
  /** The drawer is open (phones only). */
  drawerOpen?: boolean;
  onCloseDrawer?: () => void;
}

export function Sidebar({ onOpenPalette, drawerOpen = false, onCloseDrawer }: SidebarProps) {
  const location = useLocation();
  const rail = useShellMode() === 'rail';
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const { data: user } = useAuth();
  const access = useAccess();
  const { sections, attention } = useVisibleNav();
  const { theme, setTheme } = useTheme();
  const [sectionState, setSectionState] = useState(readSectionState);
  // A host that owns sign-in also owns sign-out: offered when it names its sign-out page. The MCP gateway serves no user
  // settings. With neither, no menu.
  const offersSettings = !access.gatewayMode;
  const offersSignOut = !user?.externalLogin || !!user.externalLogin.logoutUrl;
  const hasMenu = offersSettings || offersSignOut;
  const [menuOpen, setMenuOpen] = useState(false);
  const [signingOut, setSigningOut] = useState(false);
  const menuRef = useRef<HTMLDivElement>(null);
  const menuPopRef = useRef<HTMLDivElement>(null);
  const triggerRef = useRef<HTMLButtonElement>(null);

  useEffect(() => {
    if (!menuOpen) return;
    const onDown = (e: MouseEvent) => {
      if (menuRef.current && !menuRef.current.contains(e.target as Node)) {
        setMenuOpen(false);
      }
    };
    const onKey = (e: KeyboardEvent) => {
      if (e.key === 'Escape') {
        // The menu closes first; a second Escape closes the drawer.
        e.stopPropagation();
        setMenuOpen(false);
        triggerRef.current?.focus();
      }
    };
    document.addEventListener('mousedown', onDown);
    document.addEventListener('keydown', onKey, true);
    // Move focus into the menu on open.
    const items = menuPopRef.current?.querySelectorAll<HTMLElement>('[role="menuitem"]');
    items?.[0]?.focus();
    return () => {
      document.removeEventListener('mousedown', onDown);
      document.removeEventListener('keydown', onKey, true);
    };
  }, [menuOpen]);

  const onMenuKeyDown = (e: ReactKeyboardEvent) => {
    const items = Array.from(
      menuPopRef.current?.querySelectorAll<HTMLElement>('[role="menuitem"]') ?? [],
    );
    if (items.length === 0) return;
    const currentIndex = items.indexOf(document.activeElement as HTMLElement);
    if (e.key === 'ArrowDown') {
      e.preventDefault();
      items[(currentIndex + 1) % items.length].focus();
    } else if (e.key === 'ArrowUp') {
      e.preventDefault();
      items[(currentIndex - 1 + items.length) % items.length].focus();
    } else if (e.key === 'Home') {
      e.preventDefault();
      items[0].focus();
    } else if (e.key === 'End') {
      e.preventDefault();
      items[items.length - 1].focus();
    }
  };

  // "Everywhere" also ends every other session of this user (a new security stamp on the server). When the server could
  // not do that it signs nothing out (409): say so, and stay signed in.
  const handleSignOut = async (everywhere: boolean) => {
    if (signingOut) return;
    setSigningOut(true);
    // The session is the host's: Beacon's own sign-out would only clear Beacon's cookie.
    const hostLogoutUrl = user?.externalLogin?.logoutUrl;
    if (hostLogoutUrl) {
      redirectToExternalLogout(hostLogoutUrl);
      return;
    }
    try {
      await apiResult(beaconApi().POST('/beacon/api/auth/logout', { params: { query: { everywhere: everywhere ? true : undefined } } }));
    } catch {
      if (everywhere) {
        setSigningOut(false);
        toast.error('Your other sessions could not be signed out. You are still signed in here.');
        return;
      }
      // fall through — still navigate to login
    }
    setMenuOpen(false);
    queryClient.setQueryData(['auth', 'me'], null);
    await queryClient.invalidateQueries();
    void navigate('/login', { replace: true });
  };

  const isSectionOpen = (label: string, items: NavItem[]) => {
    // The section of the page the user is on is always open, so the current page is never hidden.
    if (items.some(item => isNavItemActive(location.pathname, item.slug))) return true;
    return sectionState[label] ?? !CLOSED_BY_DEFAULT.includes(label);
  };

  const toggleSection = (label: string, open: boolean) => {
    const next = { ...sectionState, [label]: !open };
    setSectionState(next);
    try {
      window.localStorage.setItem(SECTIONS_STORAGE_KEY, JSON.stringify(next));
    } catch {
      // Storage is unavailable: the choice holds until the page reloads.
    }
  };

  const nextTheme = THEME_ORDER[(THEME_ORDER.indexOf(theme) + 1) % THEME_ORDER.length];
  const ThemeIcon = THEME_ICON[theme];
  const modifier = paletteModifier();

  const renderItem = (item: NavItem, waiting: NavAttention | undefined) => {
    const isActive = isNavItemActive(location.pathname, item.slug);
    return (
      <Link
        key={item.slug}
        to={`/${item.slug}`}
        title={item.name}
        aria-current={isActive ? 'page' : undefined}
        className={cn(navItemBase, isActive && navItemActive)}
      >
        <item.Icon className="size-4 shrink-0" strokeWidth={1.75} />
        <span className={cn('flex-1 truncate', railHidden)}>{item.name}</span>
        {waiting && (
          <span
            aria-label={waiting.label}
            title={waiting.label}
            className={cn(
              'rounded-full bg-warn-bg px-1.5 text-xs font-semibold leading-[18px] text-warn tabular-nums',
              // On the rail the badge shrinks to a dot on the icon's corner.
              'rail:max-wide:absolute rail:max-wide:right-2 rail:max-wide:top-1 rail:max-wide:size-2 rail:max-wide:overflow-hidden rail:max-wide:bg-warn rail:max-wide:p-0 rail:max-wide:text-[0px]',
            )}
          >
            {waiting.count}
          </span>
        )}
      </Link>
    );
  };

  return (
    <aside
      id="app-sidebar"
      aria-label="Beacon"
      className={cn(
        'flex flex-col border-r border-border bg-surface',
        // Phones: a drawer over the page.
        'max-rail:fixed max-rail:inset-y-0 max-rail:left-0 max-rail:z-40 max-rail:w-[272px] max-rail:shadow-pop',
        'max-rail:transition-[transform,visibility] max-rail:duration-200',
        drawerOpen ? 'max-rail:visible max-rail:translate-x-0' : 'max-rail:invisible max-rail:-translate-x-full',
        // From the rail up: part of the page, pinned to the viewport.
        'rail:sticky rail:top-0 rail:h-dvh',
      )}
    >
      <div className="flex h-[52px] shrink-0 items-center gap-2 px-4 rail:max-wide:justify-center rail:max-wide:px-0">
        <img src={`${import.meta.env.BASE_URL}beacon-mark.svg`} alt="" aria-hidden="true" className="size-[22px]" />
        <span className={cn('flex-1 text-[15px] font-semibold tracking-tightish', railHidden)}>Beacon</span>
        {onCloseDrawer && (
          <button
            type="button"
            onClick={onCloseDrawer}
            aria-label="Close menu"
            className="grid size-8 place-items-center rounded-sm text-text-muted hover:bg-surface-2 hover:text-text rail:hidden"
          >
            <IconClose className="size-4" />
          </button>
        )}
      </div>

      {onOpenPalette && (
        <div className="px-3 pb-2 rail:max-wide:px-2">
          <button
            type="button"
            onClick={onOpenPalette}
            title={`Search or jump to (${modifier} K)`}
            aria-keyshortcuts="Meta+K Control+K"
            className="flex h-8 w-full items-center gap-2 rounded-sm border border-border bg-surface-sunk px-2.5 text-sm text-text-muted hover:border-border-strong hover:text-text rail:max-wide:justify-center rail:max-wide:px-0"
          >
            <IconSearch className="size-3.5 shrink-0" />
            <span className={cn('flex-1 text-left', railHidden)}>Search or jump to</span>
            <span className={cn('kbd', railHidden)}>
              {modifier} K
            </span>
          </button>
        </div>
      )}

      <nav aria-label="Pages" className="flex flex-1 flex-col gap-3 overflow-y-auto px-2 pb-3 pt-1">
        {sections.map((section, index) => {
          const open = isSectionOpen(section.label, section.items);
          const listId = `nav-section-${section.label.toLowerCase()}`;
          const hiddenWaiting = !open && section.items.some(item => attention[item.slug]);
          return (
            <div
              key={section.label}
              className={cn('flex flex-col gap-0.5', index > 0 && 'rail:max-wide:border-t rail:max-wide:border-border rail:max-wide:pt-3')}
            >
              <button
                type="button"
                aria-expanded={open}
                aria-controls={listId}
                onClick={() => toggleSection(section.label, open)}
                className={cn(
                  'flex h-6 items-center gap-1 rounded-sm px-2.5 text-left text-xs font-medium text-text-subtle hover:text-text',
                  railHidden,
                )}
              >
                <span className="flex-1">{section.label}</span>
                {hiddenWaiting && <span aria-hidden className="size-1.5 rounded-full bg-warn" />}
                {open ? <ChevronDown className="size-3" /> : <ChevronRight className="size-3" />}
              </button>
              {/* Closed sections stay in the document, hidden; the rail has no section buttons, so it shows them all.
                  The attribute decides, not a class: Tailwind 4 lets no utility show a `hidden` element. */}
              <div id={listId} hidden={!open && !rail} className="flex flex-col gap-0.5">
                {section.items.map(item => renderItem(item, attention[item.slug]))}
              </div>
            </div>
          );
        })}
        <div className="mt-auto flex flex-col gap-0.5 pt-2">{renderItem(ABOUT_ITEM, undefined)}</div>
      </nav>

      <div className="relative border-t border-border p-2" ref={menuRef}>
        {menuOpen && hasMenu && (
          <div
            ref={menuPopRef}
            role="menu"
            tabIndex={-1}
            onKeyDown={onMenuKeyDown}
            className="absolute bottom-full left-2 z-50 mb-1 w-[calc(100%-16px)] min-w-[200px] rounded-md border border-border bg-surface py-1 shadow-pop"
          >
            {offersSettings && (
              <Link
                to="/settings"
                role="menuitem"
                tabIndex={-1}
                onClick={() => setMenuOpen(false)}
                className="flex items-center gap-2 px-2.5 py-1.5 text-sm text-text hover:bg-surface-2"
              >
                <IconCog className="size-4 shrink-0 text-text-muted" />
                <span>Settings</span>
              </Link>
            )}
            {offersSignOut && (
              <button
                type="button"
                role="menuitem"
                tabIndex={-1}
                onClick={() => handleSignOut(false)}
                disabled={signingOut}
                className="flex w-full items-center gap-2 px-2.5 py-1.5 text-left text-sm text-text hover:bg-surface-2 disabled:opacity-60"
              >
                <IconLogOut className="size-4 shrink-0 text-text-muted" />
                <span>{signingOut ? 'Signing out…' : 'Sign out'}</span>
              </button>
            )}
            {!user?.externalLogin && user?.signOutEverywhereEnabled && (
              <button
                type="button"
                role="menuitem"
                tabIndex={-1}
                onClick={() => handleSignOut(true)}
                disabled={signingOut}
                title="Also ends your sessions in every other browser and device."
                className="flex w-full items-center gap-2 px-2.5 py-1.5 text-left text-sm text-text hover:bg-surface-2 disabled:opacity-60"
              >
                <IconLogOut className="size-4 shrink-0 text-text-muted" />
                <span>Sign out everywhere</span>
              </button>
            )}
          </div>
        )}
        <div className="flex items-center gap-1 rail:max-wide:flex-col-reverse">
          <button
            ref={triggerRef}
            type="button"
            aria-haspopup={hasMenu ? 'menu' : undefined}
            aria-expanded={hasMenu ? menuOpen : undefined}
            onClick={() => hasMenu && setMenuOpen(o => !o)}
            className="flex min-w-0 flex-1 items-center gap-2.5 rounded-sm px-1.5 py-1.5 text-left hover:bg-surface-2 rail:max-wide:flex-none rail:max-wide:px-1"
          >
            <span className="grid size-7 shrink-0 place-items-center rounded-full bg-brand-100 text-xs font-semibold text-brand-700 dark:text-brand-300">
              {userInitials(user?.displayName ?? user?.email)}
            </span>
            <span className={cn('min-w-0 flex-1', railHidden)}>
              <span className="block truncate text-sm font-medium leading-tight">
                {user?.displayName ?? user?.email ?? '—'}
              </span>
              <span className="block truncate text-xs leading-tight text-text-subtle">
                {user?.roles && user.roles.length > 0 ? user.roles.join(', ') : 'Authenticated'}
              </span>
            </span>
          </button>
          <button
            type="button"
            onClick={() => setTheme(nextTheme)}
            aria-label={`Theme: ${THEME_LABEL[theme]}. Switch to ${THEME_LABEL[nextTheme]}`}
            title={`Theme: ${THEME_LABEL[theme]}. Switch to ${THEME_LABEL[nextTheme]}`}
            className="grid size-8 shrink-0 place-items-center rounded-sm text-text-muted hover:bg-surface-2 hover:text-text"
          >
            <ThemeIcon className="size-4" strokeWidth={1.75} />
          </button>
        </div>
        <BuildBadge className={cn('block px-1.5 pb-0.5 pt-1.5', railHidden)} />
      </div>
    </aside>
  );
}
