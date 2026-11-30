import { Button, Kbd, Modal, ModalBody, ModalFooter, ModalHeader, Pill } from '@/components/beacon';
import { formatDateTimeSeconds, formatNumber } from '@/lib/format';
import { ContentBlock, Fact } from './LearningDetailModals';
import type { McpAuditLogItem } from './mcpAuditQueries';

const closeHint = (
  <>
    <Kbd>Esc</Kbd> close
  </>
);

/** Stored parameters are JSON; shown indented when they parse, as stored otherwise. */
function pretty(parameters: string | null): string | null {
  if (parameters === null || parameters === '') {
    return null;
  }

  try {
    return JSON.stringify(JSON.parse(parameters), null, 2);
  } catch {
    return parameters;
  }
}

function Identifier({ label, value }: { label: string; value: string | number | null }) {
  return (
    <Fact label={label}>
      {value === null || value === '' ? <span className="text-text-muted">—</span> : <span className="mono text-xs break-all">{value}</span>}
    </Fact>
  );
}

/**
 * Everything the audit holds about one call: who called, the identifiers that tie it to a session and a trace, the
 * parameters and the statements it ran. Parameters and SQL text are present only while the call's project retained them.
 */
export function McpAuditDetailModal({ call, onClose }: { call: McpAuditLogItem; onClose: () => void }) {
  return (
    <Modal open onClose={onClose} width={900} ariaLabel="Tool call">
      <ModalHeader
        eyebrow="Tool call"
        emphasis={call.tool}
        suffix={<span className="mono text-base font-normal">#{call.id}</span>}
        onClose={onClose}
      />
      <ModalBody className="flex flex-col gap-4">
        <div className="grid grid-cols-2 gap-3 sm:grid-cols-4">
          <Fact label="Time">{formatDateTimeSeconds(call.createdTime)}</Fact>
          <Fact label="Outcome">{call.errorMessage ? <Pill tone="crit">Error</Pill> : <Pill tone="ok">Success</Pill>}</Fact>
          <Fact label="Duration">{formatNumber(call.executionTimeMs)} ms</Fact>
          <Fact label="Rows">{formatNumber(call.resultRowCount)}</Fact>
          <Fact label="Project">{call.projectId === null ? '—' : `${call.projectName ?? 'Project'} #${call.projectId}`}</Fact>
          <Fact label="Data source">{call.dataSourceId === null ? '—' : `#${call.dataSourceId}`}</Fact>
          <Fact label="Caller">{call.callerName ? `${call.callerName} (${call.callerKind})` : (call.callerKind ?? '—')}</Fact>
          <Fact label="User">{call.userId === null ? '—' : `${call.userLabel ?? 'User'} #${call.userId}`}</Fact>
          <Fact label="Client">{call.clientName ? [call.clientName, call.clientVersion].filter(Boolean).join(' ') : '—'}</Fact>
          <Fact label="HTTP status">{call.httpStatusCode ?? '—'}</Fact>
          <Fact label="Response size">{call.responseBytes == null ? '—' : `${formatNumber(call.responseBytes)} bytes`}</Fact>
        </div>

        {call.errorMessage && <ContentBlock label="Error" text={call.errorMessage} />}

        <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
          <Identifier label="Caller hash" value={call.callerHash} />
          <Identifier label="API key" value={call.apiKeyId} />
          <Identifier label="MCP session" value={call.mcpSessionId} />
          <Identifier label="Upstream request id (sent by the caller)" value={call.upstreamRequestId} />
          <Identifier label="Trace id" value={call.traceId} />
          <Identifier label="Span id" value={call.spanId} />
          <Identifier label="Parameters hash" value={call.contentHash} />
        </div>

        {call.parameters === null || call.parameters === '' ? (
          <section className="flex flex-col gap-1">
            <h3 className="eyebrow m-0">Parameters</h3>
            <p className="m-0 text-sm text-text-muted">Not stored: the call had none, or its project does not retain content.</p>
          </section>
        ) : (
          <ContentBlock label="Parameters" text={pretty(call.parameters)} mono />
        )}

        <section className="flex flex-col gap-2">
          <h3 className="eyebrow m-0">Statements ({call.statements.length})</h3>
          {call.statements.length === 0 ? (
            <p className="m-0 text-sm text-text-muted">This call ran no statement on a data source.</p>
          ) : (
            call.statements.map(x => (
              <div key={x.id} className="flex flex-col gap-2 rounded-xs border border-border p-2.5">
                <div className="grid grid-cols-2 gap-3 sm:grid-cols-5">
                  <Fact label="Purpose">{x.purpose}</Fact>
                  <Fact label="Data source">{x.dataSourceId === null ? '—' : `#${x.dataSourceId}`}</Fact>
                  <Fact label="Rows">{formatNumber(x.rowCount)}</Fact>
                  <Fact label="Duration">{x.durationMs === null ? '—' : `${formatNumber(x.durationMs)} ms`}</Fact>
                  <Fact label="Result">{x.errorClass ? <Pill tone="crit">{x.errorClass}</Pill> : <Pill tone="ok">Ran</Pill>}</Fact>
                </div>
                <Identifier label="SQL hash" value={x.sqlHash} />
                {x.sql !== null && x.sql !== '' && <ContentBlock label="SQL" text={x.sql} mono />}
              </div>
            ))
          )}
        </section>
      </ModalBody>
      <ModalFooter hints={closeHint}>
        <Button size="sm" variant="secondary" type="button" onClick={onClose}>
          Close
        </Button>
      </ModalFooter>
    </Modal>
  );
}
