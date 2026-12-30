/**
 * The functional permissions the Admin role's duties are split into, as `GET /beacon/api/auth/permissions` names them.
 * An Admin holds every one; a functional role grants one and no project data (it carries no Viewer or Editor role).
 */
export const BEACON_PERMISSIONS = [
  'Approver',
  'Auditor',
  'SecurityAdmin',
  'UserAdmin',
  'DataSourceAdmin',
  'MigrationOperator',
] as const;

export type BeaconPermission = (typeof BEACON_PERMISSIONS)[number];

/** `GET /beacon/api/auth/permissions`: what the signed-in user may do now. */
export interface CurrentPermissions {
  canRead: boolean;
  canWrite: boolean;
  isAdmin: boolean;
  permissions: string[];
  /** Whether this deployment runs data migrations (`Beacon:Migrations:Enabled`, off by default). */
  migrationsEnabled?: boolean;
  /** Whether Beacon is embedded as an MCP gateway (`AddBeaconMcpGateway`): only part of the REST API is served. */
  gatewayMode?: boolean;
  /** Whether this deployment serves embedded query views (`Beacon:Embed:Enabled`, off by default). */
  embedEnabled?: boolean;
  /** Whether this deployment imports knowledge sources (`Beacon:KnowledgeSources:Enabled`, off by default). */
  knowledgeSourcesEnabled?: boolean;
  /** Whether external systems may push documents into projects (`Beacon:KnowledgeSources:Push:Enabled`, off by default). */
  pushSourcesEnabled?: boolean;
  questionAnswersEnabled?: boolean;
  /** Whether files may be uploaded as project documents (`Beacon:KnowledgeSources:Upload:Enabled`, off by default). */
  uploadSourcesEnabled?: boolean;
  /** Whether people may report gaps and suggest answers (`Beacon:KnowledgeSources:Suggestions:Enabled`, off by default). */
  knowledgeSuggestionsEnabled?: boolean;
  /** Whether this deployment imports public websites (`Beacon:KnowledgeSources:Website:Enabled`, off by default). */
  websiteSourcesEnabled?: boolean;
  /** The running build, served to signed-in callers only (it is never written into the public bundle). */
  build?: BuildInfo | null;
}

/** The server's release version and, when the build recorded it, the source commit. */
export interface BuildInfo {
  version: string;
  commit?: string | null;
}

/** What the signed-in user may do now, with the checks the pages ask. */
export interface Access {
  /** The session or its permissions are still loading; nothing a permission opens is shown yet. */
  isLoading: boolean;
  canRead: boolean;
  canWrite: boolean;
  isAdmin: boolean;
  /** The functional permissions held (an Admin's lists all six). */
  permissions: string[];
  /** True for an Admin, or a holder of the permission. */
  hasPermission: (permission: BeaconPermission) => boolean;
  hasAnyPermission: (...permissions: BeaconPermission[]) => boolean;
  /** Holds functional permissions but no role that reads project data: the pages those permissions open only. */
  isFunctionalOnly: boolean;
  /** Whether this deployment runs data migrations; while it does not, nothing of the feature is shown. */
  migrationsEnabled: boolean;
  /** The migration pages are open: the deployment runs migrations and the user holds MigrationOperator (or is an Admin). */
  opensMigrations: boolean;
  /** Beacon runs as an MCP gateway: only the projects and MCP pages are served, every other route answers 404. */
  gatewayMode: boolean;
  /** Whether this deployment serves embedded query views; while it does not, nothing of the feature is shown. */
  embedEnabled: boolean;
  /** The embed grants page is open: the deployment serves embeds and the user holds SecurityAdmin (or is an Admin). */
  opensEmbeds: boolean;
  /** Whether this deployment imports Confluence knowledge sources. */
  knowledgeSourcesEnabled: boolean;
  /** Whether external systems may push documents into projects. With every kind off, a project shows no Knowledge tab. */
  pushSourcesEnabled: boolean;
  questionAnswersEnabled: boolean;
  uploadSourcesEnabled: boolean;
  knowledgeSuggestionsEnabled: boolean;
  /** Whether this deployment imports public websites. */
  websiteSourcesEnabled: boolean;
}

export function accessOf(data: Partial<CurrentPermissions> | undefined, isLoading: boolean): Access {
  const isAdmin = data?.isAdmin === true;
  const permissions = data?.permissions ?? [];
  const held = new Set(permissions);
  const hasPermission = (permission: BeaconPermission) => isAdmin || held.has(permission);
  const migrationsEnabled = data?.migrationsEnabled === true;
  const embedEnabled = data?.embedEnabled === true;

  return {
    isLoading,
    canRead: data?.canRead === true,
    canWrite: data?.canWrite === true,
    isAdmin,
    permissions,
    hasPermission,
    hasAnyPermission: (...wanted) => wanted.some(hasPermission),
    isFunctionalOnly: data !== undefined && data.canRead === false && !isAdmin && permissions.length > 0,
    migrationsEnabled,
    opensMigrations: migrationsEnabled && hasPermission('MigrationOperator'),
    gatewayMode: data?.gatewayMode === true,
    embedEnabled,
    opensEmbeds: embedEnabled && hasPermission('SecurityAdmin'),
    knowledgeSourcesEnabled: data?.knowledgeSourcesEnabled === true,
    pushSourcesEnabled: data?.pushSourcesEnabled === true,
    questionAnswersEnabled: data?.questionAnswersEnabled === true,
    uploadSourcesEnabled: data?.uploadSourcesEnabled === true,
    knowledgeSuggestionsEnabled: data?.knowledgeSuggestionsEnabled === true,
    websiteSourcesEnabled: data?.websiteSourcesEnabled === true,
  };
}

export interface PermissionPage {
  path: string;
  label: string;
  permissions: BeaconPermission[];
  /** Only the path itself, not the pages under it (a data source's own page needs read permission). */
  exact?: boolean;
  /** A page of data migration, which exists only while the deployment runs migrations. */
  migrations?: boolean;
  /** A page of embedding, which exists only while the deployment serves embeds. */
  embed?: boolean;
}

/** The pages a functional permission opens without a Viewer or Editor role. */
export const PERMISSION_PAGES: PermissionPage[] = [
  { path: '/approvals', label: 'Approvals', permissions: ['Approver'] },
  { path: '/users', label: 'User management', permissions: ['UserAdmin'] },
  { path: '/api-keys', label: 'API keys', permissions: ['Auditor', 'UserAdmin'] },
  { path: '/mcp-overview', label: 'MCP overview', permissions: ['Auditor', 'SecurityAdmin'] },
  { path: '/mcp-settings', label: 'MCP settings', permissions: ['Auditor', 'SecurityAdmin'] },
  { path: '/admin-settings', label: 'Admin settings', permissions: ['Auditor', 'SecurityAdmin'] },
  { path: '/security-audit', label: 'Security audit', permissions: ['Auditor'] },
  { path: '/execution-log', label: 'Execution log', permissions: ['Auditor', 'SecurityAdmin'] },
  { path: '/data-sources', label: 'Data sources', permissions: ['DataSourceAdmin'], exact: true },
  { path: '/migration-jobs', label: 'Data migration', permissions: ['MigrationOperator'], migrations: true },
  { path: '/migration-history', label: 'Migration history', permissions: ['MigrationOperator'], migrations: true },
  { path: '/embeds', label: 'Embeds', permissions: ['SecurityAdmin'], embed: true },
];

/** Pages about the user themselves, open to everyone signed in. */
const PERSONAL_PAGES = ['/settings', '/about'];

/** The pages the user's functional permissions open, in sidebar order. */
export function pagesOpenedBy(access: Access): PermissionPage[] {
  return PERMISSION_PAGES
    .filter(x => access.migrationsEnabled || x.migrations !== true)
    .filter(x => access.embedEnabled || x.embed !== true)
    .filter(x => access.hasAnyPermission(...x.permissions));
}

/** Whether a user with no project data may open the page at `pathname`. */
export function opensWithoutProjectData(access: Access, pathname: string): boolean {
  if (PERSONAL_PAGES.some(x => matches(pathname, x, false))) {
    return true;
  }

  return pagesOpenedBy(access).some(x => matches(pathname, x.path, x.exact === true));
}

function matches(pathname: string, path: string, exact: boolean): boolean {
  const trimmed = pathname.length > 1 ? pathname.replace(/\/+$/, '') : pathname;
  return trimmed === path || (!exact && trimmed.startsWith(`${path}/`));
}
