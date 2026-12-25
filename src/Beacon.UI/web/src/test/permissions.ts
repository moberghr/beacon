import { http, HttpResponse } from 'msw';
import { BEACON_PERMISSIONS, type BeaconPermission, type BuildInfo } from '@/auth/access';

export interface PermissionsFixture {
  canRead?: boolean;
  canWrite?: boolean;
  isAdmin?: boolean;
  permissions?: BeaconPermission[];
  /** Whether the deployment runs data migrations; on unless a test turns it off. */
  migrationsEnabled?: boolean;
  /** Whether Beacon runs as an MCP gateway; off unless a test turns it on. */
  gatewayMode?: boolean;
  /** Whether the deployment serves embeds; off unless a test turns it on. */
  embedEnabled?: boolean;
  /** Whether the deployment imports knowledge sources; off unless a test turns it on. */
  knowledgeSourcesEnabled?: boolean;
  /** Whether external systems may push documents; off unless a test turns it on. */
  pushSourcesEnabled?: boolean;
  questionAnswersEnabled?: boolean;
  uploadSourcesEnabled?: boolean;
  knowledgeSuggestionsEnabled?: boolean;
  websiteSourcesEnabled?: boolean;
  /** The running build the server reports; none unless a test sets one. */
  build?: BuildInfo;
}

/**
 * `GET /auth/permissions` as the server answers it: reads and writes unless told otherwise, and an Admin holds every
 * functional permission.
 */
export function permissionsHandler(fixture: PermissionsFixture = {}) {
  const isAdmin = fixture.isAdmin ?? false;
  return http.get('*/beacon/api/auth/permissions', () =>
    HttpResponse.json({
      canRead: fixture.canRead ?? true,
      canWrite: fixture.canWrite ?? true,
      isAdmin,
      permissions: isAdmin ? [...BEACON_PERMISSIONS] : fixture.permissions ?? [],
      migrationsEnabled: fixture.migrationsEnabled ?? true,
      gatewayMode: fixture.gatewayMode ?? false,
      embedEnabled: fixture.embedEnabled ?? false,
      knowledgeSourcesEnabled: fixture.knowledgeSourcesEnabled ?? false,
      pushSourcesEnabled: fixture.pushSourcesEnabled ?? false,
      questionAnswersEnabled: fixture.questionAnswersEnabled ?? false,
      uploadSourcesEnabled: fixture.uploadSourcesEnabled ?? false,
      knowledgeSuggestionsEnabled: fixture.knowledgeSuggestionsEnabled ?? false,
      websiteSourcesEnabled: fixture.websiteSourcesEnabled ?? false,
      build: fixture.build ?? null,
    }),
  );
}

/** The permissions of a session holding these global roles: the `Admin` role makes it an Admin. */
export function permissionsForRoles(roles: string[]) {
  return permissionsHandler({ isAdmin: roles.some(x => x.toLowerCase() === 'admin') });
}

/** A user who holds only these functional roles: no Viewer or Editor role, so no project data. */
export function functionalOnly(...permissions: BeaconPermission[]) {
  return permissionsHandler({ canRead: false, canWrite: false, permissions });
}
