/**
 * The app's navigation: its sections and pages, who sees each, and what waits for the user on a page.
 * The sidebar and the command palette both read it through `useVisibleNav`, so they always list the same pages.
 */
import {
  Home as IconHome,
  Radio as IconTower,
  Database as IconDatabase,
  Folder as IconFolder,
  FolderTree as IconFolderTree,
  BookOpen as IconBook,
  Shield as IconShield,
  ArrowLeftRight as IconArrowsLR,
  Bot as IconBot,
  Search as IconQuery,
  Inbox as IconInbox,
  Bell as IconBell,
  Users as IconUsers,
  Check as IconCheck,
  ClipboardCheck as IconApprovals,
  Key as IconKey,
  SlidersHorizontal as IconSliders,
  Wand2 as IconWand,
  Lightbulb as IconLightbulb,
  Settings as IconCog,
  Info as IconInfo,
  ScrollText as IconAudit,
  Activity as IconMcpAudit,
  AppWindow as IconEmbed,
  Network as IconOverview,
  TerminalSquare as IconExecutionLog,
  type LucideIcon,
} from 'lucide-react';
import { useAccess, type Access, type BeaconPermission } from '@/auth/useAuth';
import { usePendingPlanCount } from '@/routes/ai-actors/queries';

export interface NavItem {
  name: string;
  Icon: LucideIcon;
  slug: string;
  count?: number;
  badge?: string;
  /** Who sees the item; omitted: everyone who reads project data. */
  visible?: (access: Access) => boolean;
}

/** Pages of project data: hidden only from a user whose roles are functional only (they would answer 403). */
export const readsProjectData = (access: Access) => !access.isFunctionalOnly;

/** Pages a functional permission opens (an Admin holds them all); hidden until the permissions are known. */
const opensFor = (...permissions: BeaconPermission[]) => (access: Access) => access.hasAnyPermission(...permissions);

export interface NavSection {
  label: string;
  items: NavItem[];
}

/** The pages the MCP gateway's admin UI serves (everything else answers 404 there). */
const GATEWAY_SLUGS = ['projects', 'mcp-overview', 'mcp-settings', 'mcp-learning', 'mcp-audit'];

const SECTIONS: NavSection[] = [
  {
    label: 'Overview',
    items: [
      // Shown to everyone: for a user with functional roles only it explains what they need to see project data.
      { name: 'Home', Icon: IconHome, slug: 'home', visible: () => true },
      { name: 'Control Tower', Icon: IconTower, slug: 'control-tower' },
    ],
  },
  {
    label: 'Data',
    items: [
      {
        name: 'Data Sources',
        Icon: IconDatabase,
        slug: 'data-sources',
        visible: access => readsProjectData(access) || access.hasPermission('DataSourceAdmin'),
      },
      { name: 'Projects', Icon: IconFolder, slug: 'projects' },
      { name: 'Data Quality', Icon: IconShield, slug: 'data-quality' },
      { name: 'Data Migration', Icon: IconArrowsLR, slug: 'migration-jobs', visible: access => access.opensMigrations },
      { name: 'AI Actors', Icon: IconBot, slug: 'ai-actors' },
    ],
  },
  {
    label: 'Alerts',
    items: [
      { name: 'Queries', Icon: IconQuery, slug: 'queries' },
      { name: 'Query Folders', Icon: IconFolderTree, slug: 'query-folders' },
      { name: 'Subscriptions', Icon: IconInbox, slug: 'subscriptions' },
      { name: 'Notifications', Icon: IconBell, slug: 'notifications' },
      { name: 'Recipients', Icon: IconUsers, slug: 'recipients' },
      { name: 'Tasks', Icon: IconCheck, slug: 'tasks' },
    ],
  },
  {
    label: 'MCP',
    items: [
      {
        name: 'MCP Overview',
        Icon: IconOverview,
        slug: 'mcp-overview',
        visible: access => readsProjectData(access) || access.hasAnyPermission('SecurityAdmin', 'Auditor'),
      },
      {
        name: 'API Keys',
        Icon: IconKey,
        slug: 'api-keys',
        visible: access => readsProjectData(access) || access.hasAnyPermission('Auditor', 'UserAdmin'),
      },
      { name: 'MCP Settings', Icon: IconSliders, slug: 'mcp-settings', visible: opensFor('Auditor', 'SecurityAdmin') },
      { name: 'MCP Playground', Icon: IconWand, slug: 'mcp-playground' },
      { name: 'MCP Learning', Icon: IconLightbulb, slug: 'mcp-learning' },
      { name: 'Glossary', Icon: IconBook, slug: 'glossary', visible: access => access.isAdmin },
      { name: 'MCP Audit', Icon: IconMcpAudit, slug: 'mcp-audit', visible: opensFor('Auditor') },
    ],
  },
  {
    label: 'Admin',
    items: [
      { name: 'Approvals', Icon: IconApprovals, slug: 'approvals', visible: opensFor('Approver') },
      { name: 'User Management', Icon: IconUsers, slug: 'users', visible: opensFor('UserAdmin') },
      { name: 'Admin Settings', Icon: IconCog, slug: 'admin-settings', visible: opensFor('Auditor', 'SecurityAdmin') },
      { name: 'Embeds', Icon: IconEmbed, slug: 'embeds', visible: access => access.opensEmbeds },
      { name: 'Security Audit', Icon: IconAudit, slug: 'security-audit', visible: opensFor('Auditor') },
      { name: 'Execution Log', Icon: IconExecutionLog, slug: 'execution-log', visible: opensFor('Auditor', 'SecurityAdmin') },
    ],
  },
];

export const ABOUT_ITEM: NavItem = { name: 'About', Icon: IconInfo, slug: 'about', visible: () => true };

/** Something on a page that waits for this user: shown as a badge on the page's entry. */
export interface NavAttention {
  count: number;
  label: string;
}

export interface VisibleNav {
  sections: NavSection[];
  attention: Record<string, NavAttention | undefined>;
}

/** Whether `pathname` is the page at `slug` or a page below it. `/queries` does not match `/queries-old`. */
export function isNavItemActive(pathname: string, slug: string): boolean {
  const href = `/${slug}`;
  return pathname === href || pathname.startsWith(`${href}/`);
}

/** The sections and pages this user sees, with what waits for them. */
export function useVisibleNav(): VisibleNav {
  const access = useAccess();
  // The AI actor plans waiting for this user's decision: a badge on AI Actors (the gateway serves no actors).
  const pendingPlans = usePendingPlanCount(!access.isLoading && !access.gatewayMode && readsProjectData(access));
  const attention: VisibleNav['attention'] = {
    'ai-actors': pendingPlans.data
      ? {
          count: pendingPlans.data,
          label: `${pendingPlans.data} AI actor ${pendingPlans.data === 1 ? 'plan' : 'plans'} pending in the projects you may decide for`,
        }
      : undefined,
  };
  const sections = SECTIONS
    .map(section => ({
      ...section,
      items: section.items.filter(
        item => (!access.gatewayMode || GATEWAY_SLUGS.includes(item.slug)) && (item.visible ?? readsProjectData)(access),
      ),
    }))
    .filter(section => section.items.length > 0);
  return { sections, attention };
}
