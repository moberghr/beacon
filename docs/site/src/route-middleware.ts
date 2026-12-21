// Scopes each doc page to its top-navigation section. The sidebar keeps only the groups of the section the page
// belongs to (opened), and previous/next follow the whole docs in sidebar order but skip the Explore showcase pages,
// which have no previous/next of their own. Starlight's own entries are filtered, never rebuilt, so the current-page
// highlight and the sidebar's saved state keep working.
import { defineRouteMiddleware, type StarlightRouteData } from '@astrojs/starlight/route-data';
import { SECTIONS, sectionOf } from './sidebar.mjs';

type SidebarEntry = StarlightRouteData['sidebar'][number];
type SidebarLink = Extract<SidebarEntry, { type: 'link' }>;

const NAV_OF_GROUP = new Map(SECTIONS.map((section) => [section.label, section.nav]));

export const onRequest = defineRouteMiddleware((context) => {
	const route = context.locals.starlightRoute;
	if (!route.hasSidebar) {
		return;
	}

	const section = sectionOf(route.id);
	const groups = route.sidebar.filter((entry): entry is Extract<SidebarEntry, { type: 'group' }> => entry.type === 'group');

	const readingOrder: SidebarLink[] = groups
		.filter((group) => NAV_OF_GROUP.get(group.label) !== 'explore')
		.flatMap((group) => group.entries.filter((entry): entry is SidebarLink => entry.type === 'link'));
	const at = readingOrder.findIndex((link) => link.isCurrent);
	if (at !== -1) {
		route.pagination = {
			prev: route.entry.data.prev === false ? undefined : readingOrder[at - 1],
			next: route.entry.data.next === false ? undefined : readingOrder[at + 1],
		};
	}

	if (section === undefined) {
		return;
	}
	const scoped = groups.filter((group) => NAV_OF_GROUP.get(group.label) === section);
	if (scoped.length === 0) {
		return;
	}
	for (const group of scoped) {
		group.collapsed = false;
	}
	route.sidebar = scoped;
});
