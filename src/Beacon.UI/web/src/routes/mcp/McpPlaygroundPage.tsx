import { useEffect, useMemo, useRef, useState } from 'react';
import { toast } from 'sonner';
import { Wand2 } from 'lucide-react';
import { PageHeader, Button, Card, Input, Select, Textarea } from '@/components/beacon';
import { ProjectPicker } from '../projects/ProjectPicker';
import { useSoleProject } from '../projects/queries';
import { describeMcpError, useMcpTools, useRunMcpTool } from './queries';

interface ChatMessage {
  id: number;
  isUser: boolean;
  text: string;
  toolName: string;
  isError: boolean;
  durationMs: number | null;
}

const MAX_ROWS_LIMIT = 1000;
const MAX_RESULTS_LIMIT = 50;
/** The chat keeps the latest messages only, and shows at most this many characters of one tool answer. */
const MAX_MESSAGES = 100;
const MAX_OUTPUT_CHARS = 100_000;

function clampInt(value: number, min: number, max: number): number {
  return Number.isFinite(value) ? Math.min(max, Math.max(min, Math.trunc(value))) : min;
}

function truncateOutput(text: string): string {
  return text.length <= MAX_OUTPUT_CHARS
    ? text
    : `${text.slice(0, MAX_OUTPUT_CHARS)}\n… output cut at ${MAX_OUTPUT_CHARS.toLocaleString('en-US')} characters`;
}

export default function McpPlaygroundPage() {
  const soleProject = useSoleProject().data ?? null;
  const toolsQ = useMcpTools();
  const runMutation = useRunMcpTool();

  const [projectId, setProjectId] = useState<number | null>(null);
  const [tool, setTool] = useState<string>('ask');
  const [text, setText] = useState('');
  const [datasource, setDatasource] = useState('');
  const [tableName, setTableName] = useState('');
  const [schemaName, setSchemaName] = useState('');
  const [maxResults, setMaxResults] = useState(20);
  const [maxRows, setMaxRows] = useState(100);
  const [signalId, setSignalId] = useState('');
  const [verdict, setVerdict] = useState<'correct' | 'incorrect'>('correct');
  const [correctedSql, setCorrectedSql] = useState('');
  const [note, setNote] = useState('');
  const [messages, setMessages] = useState<ChatMessage[]>([]);
  const chatRef = useRef<HTMLDivElement>(null);
  const messageIdRef = useRef(0);

  const toolNames = useMemo(() => toolsQ.data?.toolNames ?? [], [toolsQ.data?.toolNames]);

  // The host may leave a built-in tool out (ask, say): start on one it serves.
  useEffect(() => {
    if (toolNames.length > 0 && !toolNames.includes(tool)) {
      setTool(toolNames[0]);
    }
  }, [toolNames, tool]);

  // Auto-select sole project.
  useEffect(() => {
    if (projectId === null && soleProject) {
      setProjectId(soleProject.id);
    }
  }, [projectId, soleProject]);

  // Keep the latest messages only.
  useEffect(() => {
    if (messages.length > MAX_MESSAGES) {
      setMessages(prev => prev.slice(-MAX_MESSAGES));
    }
  }, [messages.length]);

  // Auto-scroll on new message.
  useEffect(() => {
    if (chatRef.current) {
      chatRef.current.scrollTop = chatRef.current.scrollHeight;
    }
  }, [messages.length, runMutation.isPending]);

  function buildArgs(): Record<string, unknown> {
    switch (tool) {
      case 'ask':
        return { question: text, execute: true };
      case 'search':
        return { query: text, max_results: clampInt(maxResults, 1, MAX_RESULTS_LIMIT) };
      case 'query': {
        const args: Record<string, unknown> = { sql: text, max_rows: clampInt(maxRows, 1, MAX_ROWS_LIMIT) };
        if (datasource.trim()) args.datasource_name = datasource.trim();
        return args;
      }
      case 'get_documentation': {
        const args: Record<string, unknown> = {};
        if (datasource.trim()) args.datasource_name = datasource.trim();
        if (tableName.trim()) args.table_name = tableName.trim();
        if (schemaName.trim()) args.schema_name = schemaName.trim();
        return args;
      }
      case 'feedback': {
        const args: Record<string, unknown> = { signal_id: Number(signalId.trim()), verdict };
        if (correctedSql.trim()) args.corrected_sql = correctedSql.trim();
        if (note.trim()) args.note = note.trim();
        return args;
      }
      default:
        return {};
    }
  }

  function displayText(): string {
    switch (tool) {
      case 'ask':
        return text;
      case 'search':
        return `search: ${text}`;
      case 'query':
        return `${datasource ? `[${datasource}] ` : ''}${text}`;
      case 'get_documentation':
        return [datasource, tableName, schemaName].filter(Boolean).join(' / ') || 'Project documentation';
      case 'feedback':
        return `feedback: signal ${signalId} → ${verdict}`;
      default:
        return 'get_context';
    }
  }

  function send() {
    if (runMutation.isPending) return;
    if (projectId === null) {
      toast.warning('Select a project first.');
      return;
    }
    const args = buildArgs();
    const display = displayText();
    setMessages(prev => [
      ...prev,
      { id: messageIdRef.current++, isUser: true, text: display, toolName: tool, isError: false, durationMs: null },
    ]);
    const startedAt = performance.now();
    runMutation.mutate(
      { toolName: tool, projectId, arguments: args },
      {
        onSuccess: r => {
          const ms = Math.round(performance.now() - startedAt);
          setMessages(prev => [
            ...prev,
            { id: messageIdRef.current++, isUser: false, text: truncateOutput(r.text), toolName: tool, isError: r.isError, durationMs: ms },
          ]);
          // Don't wipe the SQL the user is iterating on. The `query` tool's textarea stays editable
          // during the run, so clearing it on success would discard in-progress edits.
          if (tool !== 'query') {
            setText('');
          }
        },
        onError: err => {
          setMessages(prev => [
            ...prev,
            {
              id: messageIdRef.current++,
              isUser: false,
              text: describeMcpError(err, 'Tool execution failed'),
              toolName: tool,
              isError: true,
              durationMs: null,
            },
          ]);
        },
      },
    );
  }

  function handleKeyDown(e: React.KeyboardEvent<HTMLInputElement | HTMLTextAreaElement>) {
    if (e.key === 'Enter' && !e.shiftKey && !e.nativeEvent.isComposing && tool !== 'query') {
      e.preventDefault();
      send();
    }
  }

  const canSend =
    !runMutation.isPending &&
    projectId !== null &&
    (tool === 'get_context' ||
      tool === 'get_documentation' ||
      (tool === 'feedback' ? /^\d+$/.test(signalId.trim()) : text.trim().length > 0));

  return (
    <div className="flex flex-col gap-3 p-7 h-[calc(100vh-80px)]">
      <PageHeader
        icon={Wand2}
        title="MCP playground"
        description="Test MCP tools interactively. Select a project and start asking questions."
        actions={
          <>
            <ProjectPicker
              value={projectId}
              selectedLabel={soleProject?.id === projectId ? soleProject?.name : undefined}
              onSelect={x => setProjectId(x?.id ?? null)}
              className="min-w-[14rem]"
            />
            <Select
              value={toolNames.length === 0 ? '' : tool}
              onChange={e => setTool(e.target.value)}
              disabled={toolNames.length === 0}
            >
              {toolNames.length === 0 && (
                <option value="" disabled>Tools</option>
              )}
              {toolNames.map(t => (
                <option key={t} value={t}>{t}</option>
              ))}
            </Select>
            <Button
              type="button"
              onClick={() => setMessages([])}
              disabled={messages.length === 0}
            >
              Clear
            </Button>
          </>
        }
      />

      <div
        ref={chatRef}
        aria-live="polite"
        className="flex-1 overflow-y-auto p-4 flex flex-col gap-3 bg-surface-2 border border-border rounded-md"
      >
        {messages.length === 0 ? (
          <div className="text-text-muted text-center m-auto">
            Select a project and ask a question to get started.
          </div>
        ) : (
          messages.map(m => <MessageBubble key={m.id} msg={m} />)
        )}
        {runMutation.isPending && (
          <div className="text-text-muted">Executing {tool}…</div>
        )}
      </div>

      <Card className="p-3">
        {tool === 'ask' && (
          <div className="flex gap-2">
            <Input
              className="flex-1"
              value={text}
              onChange={e => setText(e.target.value)}
              onKeyDown={handleKeyDown}
              placeholder="Ask a question about your data…"
              disabled={runMutation.isPending}
            />
            <Button variant="primary" type="button" onClick={send} disabled={!canSend}>
              Send
            </Button>
          </div>
        )}
        {tool === 'search' && (
          <div className="flex gap-2">
            <Input
              className="flex-1"
              value={text}
              onChange={e => setText(e.target.value)}
              onKeyDown={handleKeyDown}
              placeholder="Keyword (e.g. customer, revenue)"
              disabled={runMutation.isPending}
            />
            <Input
              type="number"
              min={1}
              max={MAX_RESULTS_LIMIT}
              value={maxResults}
              onChange={e => setMaxResults(clampInt(Number(e.target.value), 1, MAX_RESULTS_LIMIT))}
              className="w-20"
            />
            <Button variant="primary" type="button" onClick={send} disabled={!canSend}>
              Send
            </Button>
          </div>
        )}
        {tool === 'query' && (
          <div className="flex flex-col gap-2">
            <div className="flex gap-2">
              <Input
                className="flex-1"
                value={datasource}
                onChange={e => setDatasource(e.target.value)}
                placeholder="Data source name"
              />
              <Input
                type="number"
                min={1}
                max={MAX_ROWS_LIMIT}
                value={maxRows}
                onChange={e => setMaxRows(clampInt(Number(e.target.value), 1, MAX_ROWS_LIMIT))}
                className="w-24"
              />
              <Button variant="primary" type="button" onClick={send} disabled={!canSend}>
                Send
              </Button>
            </div>
            <Textarea
              rows={3}
              value={text}
              onChange={e => setText(e.target.value)}
              placeholder="SELECT * FROM …"
            />
          </div>
        )}
        {tool === 'get_documentation' && (
          <div className="flex gap-2">
            <Input
              className="flex-1"
              value={datasource}
              onChange={e => setDatasource(e.target.value)}
              placeholder="Data source (optional)"
            />
            <Input
              className="flex-1"
              value={tableName}
              onChange={e => setTableName(e.target.value)}
              placeholder="Table (optional)"
            />
            <Input
              className="flex-1"
              value={schemaName}
              onChange={e => setSchemaName(e.target.value)}
              placeholder="Schema (optional)"
            />
            <Button variant="primary" type="button" onClick={send} disabled={!canSend}>
              Send
            </Button>
          </div>
        )}
        {tool === 'get_context' && (
          <div className="flex gap-2 items-center">
            <span className="text-text-muted flex-1">
              No parameters — click send for the project overview.
            </span>
            <Button variant="primary" type="button" onClick={send} disabled={!canSend}>
              Send
            </Button>
          </div>
        )}
        {tool === 'feedback' && (
          <div className="flex flex-col gap-2">
            <div className="flex gap-2">
              <Input
                className="w-32"
                value={signalId}
                onChange={e => setSignalId(e.target.value)}
                placeholder="signal_id"
                disabled={runMutation.isPending}
              />
              <Select value={verdict} onChange={e => setVerdict(e.target.value as 'correct' | 'incorrect')}>
                <option value="correct">correct</option>
                <option value="incorrect">incorrect</option>
              </Select>
              <Input
                className="flex-1"
                value={note}
                onChange={e => setNote(e.target.value)}
                placeholder="Note (optional)"
              />
              <Button variant="primary" type="button" onClick={send} disabled={!canSend}>
                Send
              </Button>
            </div>
            <Textarea
              rows={2}
              value={correctedSql}
              onChange={e => setCorrectedSql(e.target.value)}
              placeholder="Corrected SQL (optional)"
            />
            <p className="m-0 text-xs text-text-muted">
              Feedback is recorded for an Admin to review. A correct verdict does not become a golden example by itself:
              an Admin promotes it from the golden candidates. Corrected SQL is kept only when it passes Beacon&apos;s SQL
              check; the answer says when it was not kept, and why — the verdict is recorded either way.
            </p>
          </div>
        )}
      </Card>
    </div>
  );
}

function MessageBubble({ msg }: { msg: ChatMessage }) {
  if (msg.isUser) {
    return (
      <div className="flex justify-end">
        <div
          className="max-w-[75%] p-2.5 bg-brand-50 border border-brand-200 shadow-sm"
          style={{ borderRadius: '12px 12px 0 12px' }}
        >
          <div className="whitespace-pre-wrap text-sm">{msg.text}</div>
          <div className="text-text-muted text-[11px] mt-1">{msg.toolName}</div>
        </div>
      </div>
    );
  }
  return (
    <div className="flex justify-start">
      <div
        className={`max-w-[85%] p-2.5 bg-surface border shadow-sm ${msg.isError ? 'border-crit' : 'border-border'}`}
        style={{ borderRadius: '12px 12px 12px 0' }}
      >
        {msg.isError && (
          <div className="text-crit font-semibold mb-1">Error</div>
        )}
        <pre className="whitespace-pre-wrap break-words m-0 text-[13px] mono">
          {msg.text}
        </pre>
        {msg.durationMs !== null && (
          <div className="text-text-muted text-[11px] mt-1">{msg.durationMs} ms</div>
        )}
      </div>
    </div>
  );
}
