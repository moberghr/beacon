import { useEffect, useMemo, useState, type ReactNode } from 'react';
import { Plus, Trash2, X } from 'lucide-react';
import { Banner, Button, Input, Pill, Select } from '@/components/beacon';
import { ProjectPicker } from '@/routes/projects/ProjectPicker';
import {
  useMcpCallerGrants,
  useUpdateMcpCallerGrants,
  type McpAccessMappingGrant,
  type McpCallerGrantSet,
  type McpGroupProjectsGrant,
} from './queries';

const ROLES = ['Viewer', 'Editor'] as const;

/**
 * Which projects and roles an Entra app role or group gives its holders. The deployment's entries
 * (`Beacon:Mcp:Callers:Users`) are read only; an Admin adds stored entries, which add to them and never replace them.
 */
export function McpCallerGrantsEditor() {
  const { data, isLoading, isError } = useMcpCallerGrants();
  const save = useUpdateMcpCallerGrants();
  const [draft, setDraft] = useState<McpCallerGrantSet>({ groupProjects: [], accessMappings: [] });
  // The stored grants the draft started from. A reload that brings other stored grants never replaces unsaved edits.
  const [base, setBase] = useState<McpCallerGrantSet | null>(null);

  const dirty = useMemo(() => !!base && JSON.stringify(draft) !== JSON.stringify(base), [base, draft]);
  const storedChanged = !!data && !!base && JSON.stringify(data.stored) !== JSON.stringify(base);

  useEffect(() => {
    if (data && (!base || !dirty)) {
      setBase(data.stored);
      setDraft(structuredClone(data.stored));
    }
    // Only a new answer from the server moves the draft; edits never do.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [data]);

  const reload = () => {
    if (data) {
      setBase(data.stored);
      setDraft(structuredClone(data.stored));
    }
  };

  if (isLoading) {
    return <p className="m-0 text-sm text-text-muted">Loading the caller grants…</p>;
  }

  if (isError || !data) {
    return <Banner tone="warn" title="The caller grants could not be loaded" sub="Try again in a moment." />;
  }

  const canEdit = data.canEdit;
  const removesMapping = (base ?? data.stored).accessMappings.some(
    x => !draft.accessMappings.some(y => y.key.toLowerCase() === x.key.toLowerCase()),
  );

  const setProjects = (index: number, next: McpGroupProjectsGrant) =>
    setDraft(d => ({ ...d, groupProjects: d.groupProjects.map((x, i) => (i === index ? next : x)) }));
  const setMapping = (index: number, next: McpAccessMappingGrant) =>
    setDraft(d => ({ ...d, accessMappings: d.accessMappings.map((x, i) => (i === index ? next : x)) }));

  return (
    <div className="flex flex-col gap-4">
      {data.unreadableEntries > 0 && (
        <Banner
          tone="warn"
          title={`${data.unreadableEntries} stored ${data.unreadableEntries === 1 ? 'grant' : 'grants'} could not be read`}
          sub="They grant nothing and are not listed below. Saving the grants removes them; the settings history keeps what they held."
        />
      )}

      <section className="flex flex-col gap-2" aria-label="Projects by app role or group">
        <h3 className="m-0 text-sm font-semibold text-text">Projects by app role or group</h3>
        <p className="m-0 text-xs text-text-muted">
          A caller holding the app role or group reaches these projects over MCP, next to the projects every user gets.
        </p>
        {data.configured.groupProjects.map(x => (
          <Entry key={`configured:${x.key}`} entryKey={x.key} source="Deployment">
            <Chips values={x.projectIds.map(projectLabel)} empty="No projects" />
          </Entry>
        ))}
        {draft.groupProjects.map((x, index) =>
          canEdit ? (
            <EditableEntry
              key={index}
              entryKey={x.key}
              label={`Projects grant ${index + 1}`}
              onKey={key => setProjects(index, { ...x, key })}
              onRemove={() => setDraft(d => ({ ...d, groupProjects: d.groupProjects.filter((_, i) => i !== index) }))}
            >
              <div className="flex flex-wrap items-center gap-1.5">
                {x.projectIds.map(id => (
                  <RemovableChip
                    key={id}
                    label={projectLabel(id)}
                    onRemove={() => setProjects(index, { ...x, projectIds: x.projectIds.filter(y => y !== id) })}
                  />
                ))}
              </div>
              <ProjectPicker
                value={null}
                ariaLabel={`Add a project to projects grant ${index + 1}`}
                placeholder="Add a project…"
                onSelect={project => {
                  if (project && !x.projectIds.includes(project.id)) {
                    setProjects(index, { ...x, projectIds: [...x.projectIds, project.id] });
                  }
                }}
              />
            </EditableEntry>
          ) : (
            <Entry key={`stored:${x.key}`} entryKey={x.key} source="Stored">
              <Chips values={x.projectIds.map(projectLabel)} empty="No projects" />
            </Entry>
          ),
        )}
        {data.configured.groupProjects.length === 0 && draft.groupProjects.length === 0 && (
          <p className="m-0 text-sm text-text-muted">No app role or group gives projects.</p>
        )}
        {canEdit && (
          <div>
            <Button
              size="sm"
              icon={<Plus />}
              onClick={() => setDraft(d => ({ ...d, groupProjects: [...d.groupProjects, { key: '', projectIds: [] }] }))}
            >
              Add projects grant
            </Button>
          </div>
        )}
      </section>

      <section className="flex flex-col gap-2" aria-label="Access mappings">
        <h3 className="m-0 text-sm font-semibold text-text">Access mappings</h3>
        <p className="m-0 text-xs text-text-muted">
          A caller holding the app role or group gets this global role and these project memberships in Beacon. Viewer or
          Editor only.
        </p>
        {data.manageMembership === 'Off' && (
          <p className="m-0 text-xs text-text-muted">
            Not applied: <span className="mono">Users:ManageMembership</span> is Off in the deployment&apos;s configuration.
          </p>
        )}
        {data.configured.accessMappings.map(x => (
          <Entry key={`configured:${x.key}`} entryKey={x.key} source="Deployment">
            <Chips values={mappingLabels(x)} empty="Gives nothing" />
          </Entry>
        ))}
        {draft.accessMappings.map((x, index) =>
          canEdit ? (
            <EditableEntry
              key={index}
              entryKey={x.key}
              label={`Access mapping ${index + 1}`}
              onKey={key => setMapping(index, { ...x, key })}
              onRemove={() => setDraft(d => ({ ...d, accessMappings: d.accessMappings.filter((_, i) => i !== index) }))}
            >
              <label className="flex items-center gap-2 text-xs text-text-muted">
                Global role
                <Select
                  className="w-32"
                  aria-label={`Global role of access mapping ${index + 1}`}
                  value={x.globalRole ?? ''}
                  onChange={e => setMapping(index, { ...x, globalRole: e.target.value || null })}
                >
                  <option value="">None</option>
                  {ROLES.map(role => (
                    <option key={role} value={role}>
                      {role}
                    </option>
                  ))}
                </Select>
              </label>
              {x.projects.map(project => (
                <div key={project.projectId} className="flex items-center gap-2 text-sm">
                  <span className="mono text-xs">{projectLabel(project.projectId)}</span>
                  <Select
                    className="w-32"
                    aria-label={`Role in ${projectLabel(project.projectId)} of access mapping ${index + 1}`}
                    value={project.role}
                    onChange={e =>
                      setMapping(index, {
                        ...x,
                        projects: x.projects.map(y =>
                          y.projectId === project.projectId ? { ...y, role: e.target.value } : y,
                        ),
                      })
                    }
                  >
                    {ROLES.map(role => (
                      <option key={role} value={role}>
                        {role}
                      </option>
                    ))}
                  </Select>
                  <Button
                    size="sm"
                    variant="ghost"
                    icon={<X />}
                    aria-label={`Remove ${projectLabel(project.projectId)} from access mapping ${index + 1}`}
                    onClick={() =>
                      setMapping(index, { ...x, projects: x.projects.filter(y => y.projectId !== project.projectId) })
                    }
                  />
                </div>
              ))}
              <ProjectPicker
                value={null}
                ariaLabel={`Add a project to access mapping ${index + 1}`}
                placeholder="Add a project…"
                onSelect={project => {
                  if (project && !x.projects.some(y => y.projectId === project.id)) {
                    setMapping(index, { ...x, projects: [...x.projects, { projectId: project.id, role: 'Viewer' }] });
                  }
                }}
              />
            </EditableEntry>
          ) : (
            <Entry key={`stored:${x.key}`} entryKey={x.key} source="Stored">
              <Chips values={mappingLabels(x)} empty="Gives nothing" />
            </Entry>
          ),
        )}
        {data.configured.accessMappings.length === 0 && draft.accessMappings.length === 0 && (
          <p className="m-0 text-sm text-text-muted">No app role or group gives a role or a project membership.</p>
        )}
        {canEdit && (
          <div>
            <Button
              size="sm"
              icon={<Plus />}
              onClick={() =>
                setDraft(d => ({ ...d, accessMappings: [...d.accessMappings, { key: '', globalRole: null, projects: [] }] }))
              }
            >
              Add access mapping
            </Button>
          </div>
        )}
      </section>

      {canEdit ? (
        <div className="flex flex-col gap-2">
          {dirty && removesMapping && data.manageMembership === 'Managed' && (
            <Banner
              tone="warn"
              title="Removing a mapping takes access away"
              sub="Roles and memberships this mapping gave are removed at each user's next MCP call, unless another mapping still gives them."
            />
          )}
          {dirty && storedChanged && (
            <Banner
              tone="warn"
              title="The stored grants changed while you were editing"
              sub="Someone else saved other grants, so a save from here is refused. Discard your changes to load the current ones, then make your change again."
            />
          )}
          <div className="flex items-center gap-3">
            <Button
              variant="primary"
              disabled={!dirty || save.isPending}
              onClick={() => save.mutate({ ...draft, expectedVersion: data.version }, { onSuccess: () => setBase(structuredClone(draft)) })}
            >
              Save grants
            </Button>
            {dirty && (
              <Button variant="ghost" disabled={save.isPending} onClick={reload}>
                Discard changes
              </Button>
            )}
            <span className="text-xs text-text-muted">
              Stored grants add to the deployment&apos;s and take effect at a caller&apos;s next call.
            </span>
          </div>
        </div>
      ) : (
        <p className="m-0 text-xs text-text-muted">Only an Admin can add or change stored grants.</p>
      )}
    </div>
  );
}

function projectLabel(id: number): string {
  return `Project ${id}`;
}

function mappingLabels(mapping: McpAccessMappingGrant): string[] {
  return [
    ...(mapping.globalRole ? [`Global role: ${mapping.globalRole}`] : []),
    ...mapping.projects.map(x => `${projectLabel(x.projectId)}: ${x.role}`),
  ];
}

function Entry({ entryKey, source, children }: { entryKey: string; source: 'Deployment' | 'Stored'; children: ReactNode }) {
  return (
    <div className="grid grid-cols-[minmax(0,16rem)_minmax(0,1fr)] gap-3 text-sm">
      <div className="flex flex-wrap items-center gap-2 text-text-muted break-words">
        <span className="mono">{entryKey}</span>
        <Pill tone={source === 'Deployment' ? 'neutral' : 'info'}>{source}</Pill>
      </div>
      <div className="text-text break-words">{children}</div>
    </div>
  );
}

function EditableEntry({
  entryKey,
  label,
  onKey,
  onRemove,
  children,
}: {
  entryKey: string;
  label: string;
  onKey: (key: string) => void;
  onRemove: () => void;
  children: ReactNode;
}) {
  return (
    <div role="group" aria-label={label} className="flex flex-col gap-2 rounded-md border border-border bg-surface p-3">
      <div className="flex items-center gap-2">
        <Input
          className="mono max-w-md"
          aria-label={`App role value or group object id of ${label.toLowerCase()}`}
          placeholder="App role value or group object id"
          value={entryKey}
          onChange={e => onKey(e.target.value)}
        />
        <Pill tone="info">Stored</Pill>
        <Button size="sm" variant="ghost" icon={<Trash2 />} onClick={onRemove}>
          Remove
        </Button>
      </div>
      {children}
    </div>
  );
}

function Chips({ values, empty }: { values: string[]; empty: string }) {
  if (values.length === 0) {
    return <span className="text-text-muted">{empty}</span>;
  }

  return (
    <ul className="m-0 p-0 list-none flex flex-col gap-1">
      {values.map(x => (
        <li key={x} className="mono text-xs">
          {x}
        </li>
      ))}
    </ul>
  );
}

function RemovableChip({ label, onRemove }: { label: string; onRemove: () => void }) {
  return (
    <span className="inline-flex items-center gap-1 px-2 py-0.5 rounded-xs bg-surface-2 border border-border mono text-xs">
      {label}
      <button
        type="button"
        aria-label={`Remove ${label}`}
        className="border-none bg-transparent p-0 cursor-pointer text-text-muted hover:text-text"
        onClick={onRemove}
      >
        <X className="size-3" />
      </button>
    </span>
  );
}
