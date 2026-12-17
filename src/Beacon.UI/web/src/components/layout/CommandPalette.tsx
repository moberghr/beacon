import { useEffect, useId, useMemo, useRef, useState, type KeyboardEvent as ReactKeyboardEvent } from 'react';
import { createPortal } from 'react-dom';
import { useNavigate } from 'react-router-dom';
import {
  CornerDownLeft,
  Monitor,
  Moon,
  Plus,
  Rows3,
  Rows4,
  Search,
  Settings,
  Sun,
  type LucideIcon,
} from 'lucide-react';
import { cn } from '@/lib/utils';
import { outsidePress, supportsClosedBy, useModalRef } from '@/components/ui/modal';
import { useAccess } from '@/auth/useAuth';
import { useTheme } from '@/lib/useTheme';
import { setDensity, useDensity } from '@/lib/useDensity';
import { ABOUT_ITEM, readsProjectData, useVisibleNav } from './nav';

interface Command {
  id: string;
  label: string;
  /** The group it is listed under: "Pages" or "Actions". */
  group: 'Pages' | 'Actions';
  /** Where a page sits, shown after its name. */
  hint?: string;
  Icon: LucideIcon;
  run: () => void;
}

interface CommandPaletteProps {
  open: boolean;
  onClose: () => void;
}

/** Rank of `label` for `query`: 0 starts with it, 1 a word starts with it, 2 contains it, -1 no match. */
function rank(label: string, query: string): number {
  const text = label.toLowerCase();
  if (text.startsWith(query)) return 0;
  if (text.split(/\s+/).some(word => word.startsWith(query))) return 1;
  return text.includes(query) ? 2 : -1;
}

/**
 * The command palette: every page this user can open, and a few actions. It lists pages and actions only; it does
 * not search the data.
 */
export function CommandPalette({ open, onClose }: CommandPaletteProps) {
  // Mounted only while open, so every opening starts with an empty search.
  if (!open) return null;
  return <OpenCommandPalette onClose={onClose} />;
}

function OpenCommandPalette({ onClose }: Pick<CommandPaletteProps, 'onClose'>) {
  const navigate = useNavigate();
  const access = useAccess();
  const { sections } = useVisibleNav();
  const { theme, setTheme } = useTheme();
  const density = useDensity();
  const [query, setQuery] = useState('');
  const [activeIndex, setActiveIndex] = useState(0);
  const inputRef = useRef<HTMLInputElement>(null);
  const listRef = useRef<HTMLDivElement>(null);
  const listId = useId();

  const commands = useMemo<Command[]>(() => {
    const go = (path: string) => () => {
      void navigate(path);
    };
    const pages: Command[] = sections.flatMap(section =>
      section.items.map(item => ({
        id: `page:${item.slug}`,
        label: item.name,
        group: 'Pages' as const,
        hint: section.label,
        Icon: item.Icon,
        run: go(`/${item.slug}`),
      })),
    );
    if (!access.gatewayMode) {
      pages.push({ id: 'page:settings', label: 'Settings', group: 'Pages', hint: 'Your account', Icon: Settings, run: go('/settings') });
    }
    pages.push({ id: 'page:about', label: ABOUT_ITEM.name, group: 'Pages', Icon: ABOUT_ITEM.Icon, run: go('/about') });

    const actions: Command[] = [];
    if (!access.isLoading && !access.gatewayMode && readsProjectData(access)) {
      actions.push({ id: 'action:new-query', label: 'New query', group: 'Actions', Icon: Plus, run: go('/queries/new') });
    }
    if (theme !== 'light') {
      actions.push({ id: 'action:theme-light', label: 'Use the light theme', group: 'Actions', Icon: Sun, run: () => setTheme('light') });
    }
    if (theme !== 'dark') {
      actions.push({ id: 'action:theme-dark', label: 'Use the dark theme', group: 'Actions', Icon: Moon, run: () => setTheme('dark') });
    }
    if (theme !== 'system') {
      actions.push({ id: 'action:theme-system', label: 'Match the system theme', group: 'Actions', Icon: Monitor, run: () => setTheme('system') });
    }
    actions.push(
      density === 'compact'
        ? { id: 'action:density', label: 'Use comfortable rows in lists', group: 'Actions', Icon: Rows3, run: () => setDensity('comfortable') }
        : { id: 'action:density', label: 'Use compact rows in lists', group: 'Actions', Icon: Rows4, run: () => setDensity('compact') },
    );
    return [...pages, ...actions];
  }, [sections, access, theme, density, navigate, setTheme]);

  const results = useMemo(() => {
    const needle = query.trim().toLowerCase();
    if (!needle) return commands;
    return commands
      .map((command, index) => ({ command, index, score: rank(command.label, needle) }))
      .filter(x => x.score >= 0)
      .toSorted((a, b) => a.score - b.score || a.index - b.index)
      .map(x => x.command);
  }, [commands, query]);

  // A native modal dialog: the browser keeps focus in it and returns focus to where it was when it closes.
  const modalRef = useModalRef(onClose);
  const backdropPress = useMemo(() => outsidePress(() => onClose()), [onClose]);

  useEffect(() => {
    inputRef.current?.focus();
  }, []);

  useEffect(() => {
    listRef.current?.querySelector('[aria-selected="true"]')?.scrollIntoView?.({ block: 'nearest' });
  }, [activeIndex]);

  const runCommand = (command: Command | undefined) => {
    if (!command) return;
    onClose();
    command.run();
  };

  const onKeyDown = (e: ReactKeyboardEvent) => {
    if (e.key === 'Escape') {
      // Answered here, so the Escape is marked as taken for whatever is open behind the palette.
      e.preventDefault();
      e.stopPropagation();
      onClose();
    } else if (e.key === 'ArrowDown') {
      e.preventDefault();
      setActiveIndex(index => (results.length === 0 ? 0 : (index + 1) % results.length));
    } else if (e.key === 'ArrowUp') {
      e.preventDefault();
      setActiveIndex(index => (results.length === 0 ? 0 : (index - 1 + results.length) % results.length));
    } else if (e.key === 'Enter') {
      e.preventDefault();
      runCommand(results[activeIndex]);
    } else if (e.key === 'Tab') {
      // The input is the palette's only stop: focus stays in it while the palette is open.
      e.preventDefault();
    }
  };

  const activeId = results[activeIndex] ? `${listId}-${results[activeIndex].id}` : undefined;
  const sectioned = !query.trim();

  return createPortal(
    // oxlint-disable-next-line jsx-a11y/no-noninteractive-element-interactions -- keys typed anywhere in the dialog move the selection
    <dialog
      ref={modalRef}
      {...{ closedby: 'any' }}
      aria-label="Search or jump to"
      onKeyDown={onKeyDown}
      onCancel={e => {
        // The dialog closes by leaving the page, so the browser's own close is cancelled.
        e.preventDefault();
        onClose();
      }}
      {...(supportsClosedBy() ? {} : backdropPress)}
      className="m-0 mx-auto mt-[12vh] max-h-[min(520px,70vh)] w-[min(100%-2rem,560px)] max-w-none flex-col overflow-hidden rounded-lg border border-border bg-surface p-0 text-text shadow-pop outline-hidden backdrop:bg-[oklch(20%_0.02_275/0.32)] open:flex"
    >
        <div className="flex items-center gap-2.5 border-b border-border px-4">
          <Search className="size-4 shrink-0 text-text-subtle" aria-hidden />
          <input
            ref={inputRef}
            role="combobox"
            aria-expanded="true"
            aria-controls={listId}
            aria-activedescendant={activeId}
            aria-autocomplete="list"
            aria-label="Search pages and actions"
            value={query}
            onChange={e => {
              setQuery(e.target.value);
              setActiveIndex(0);
            }}
            placeholder="Search pages and actions"
            autoComplete="off"
            spellCheck={false}
            className="h-12 min-w-0 flex-1 bg-transparent text-base text-text outline-hidden placeholder:text-text-subtle focus-visible:outline-hidden"
          />
          <span className="kbd" aria-hidden>
            Esc
          </span>
        </div>
        <div ref={listRef} id={listId} role="listbox" aria-label="Results" className="min-h-0 flex-1 overflow-y-auto p-1.5">
          {results.length === 0 && (
            <p className="m-0 px-3 py-6 text-center text-sm text-text-muted">
              No page or action matches “{query.trim()}”.
            </p>
          )}
          {results.map((command, index) => {
            const startsGroup = sectioned && (index === 0 || results[index - 1].group !== command.group);
            const active = index === activeIndex;
            return (
              <div key={command.id} role="presentation">
                {startsGroup && (
                  <div role="presentation" className="px-2.5 pb-1 pt-2 text-xs font-medium text-text-subtle">
                    {command.group}
                  </div>
                )}
                {/* oxlint-disable-next-line jsx-a11y/click-events-have-key-events, jsx-a11y/interactive-supports-focus -- focus stays in the input; the option is named by aria-activedescendant */}
                <div
                  id={`${listId}-${command.id}`}
                  role="option"
                  aria-selected={active}
                  onMouseMove={() => setActiveIndex(index)}
                  onClick={() => runCommand(command)}
                  className={cn(
                    'flex h-9 cursor-pointer items-center gap-2.5 rounded-sm px-2.5 text-sm text-text',
                    active && 'bg-brand-50 text-brand-700 dark:text-brand-300',
                  )}
                >
                  <command.Icon className="size-4 shrink-0 opacity-70" strokeWidth={1.75} aria-hidden />
                  <span className="min-w-0 flex-1 truncate">{command.label}</span>
                  {command.hint && (
                    <span className={cn('text-xs', active ? 'text-text-muted' : 'text-text-subtle')}>{command.hint}</span>
                  )}
                  {active && <CornerDownLeft className="size-3.5 text-text-subtle" aria-hidden />}
                </div>
              </div>
            );
          })}
        </div>
    </dialog>,
    document.body,
  );
}
