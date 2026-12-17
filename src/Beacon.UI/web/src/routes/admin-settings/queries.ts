import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { unwrap } from '@/lib/api';
import { beaconApi, apiResult } from '@/api/client';
import { AiProvider, BedrockAuthMode } from '@/lib/enums';
import { createSimpleMutation } from '@/lib/mutations';

export const AI_PROVIDER_LABEL: Record<number, string> = {
  [AiProvider.OpenAI]: 'OpenAI',
  [AiProvider.Claude]: 'Anthropic',
  [AiProvider.AzureOpenAI]: 'Azure OpenAI',
  [AiProvider.Bedrock]: 'AWS Bedrock',
};

export const BEDROCK_AUTH_MODE_LABEL: Record<number, string> = {
  [BedrockAuthMode.IamRole]: 'IAM role',
  [BedrockAuthMode.AccessKey]: 'Access keys',
  [BedrockAuthMode.TemporaryCredentials]: 'Temporary credentials',
};

export interface AdminSettingsView {
  baseUrl: string | null;
  llmProvider: AiProvider | null;
  llmApiKeySet: boolean;
  llmEndpointSet: boolean;
  llmRegion: string | null;
  llmSessionTokenSet: boolean;
  llmAwsAccessKeyIdSet: boolean;
  llmAwsSecretAccessKeySet: boolean;
  llmBedrockAuthMode: BedrockAuthMode;
  llmModel: string | null;
  llmFastModel: string | null;
  llmMaxConcurrentRequests: number;
  llmTokensPerMinute: number;
  llmRequestsPerMinute: number;
  llmMonthlyBudget: number;
  /** Whether the requests and tokens per minute are enforced; absent from a server that predates the setting. */
  llmRateLimitsEnabled?: boolean;
}

export interface AdminSettingHistoryEntry {
  settingKey: string;
  oldValue: string | null;
  newValue: string | null;
  changedAt: string;
  changedByUserId: string | null;
}

interface GetAdminSettingsResult {
  settings: AdminSettingsView;
  history: AdminSettingHistoryEntry[];
}

export interface UpdateAdminSettingsPayload {
  baseUrl: string | null;
  llmProvider: AiProvider | null;
  llmModel: string | null;
  llmFastModel: string | null;
  llmRegion: string | null;
  llmBedrockAuthMode: BedrockAuthMode;
  // null = leave unchanged, string = replace
  llmApiKey: string | null;
  llmEndpoint: string | null;
  llmSessionToken: string | null;
  llmAwsAccessKeyId: string | null;
  llmAwsSecretAccessKey: string | null;
  llmMaxConcurrentRequests: number;
  llmTokensPerMinute: number;
  llmRequestsPerMinute: number;
  llmMonthlyBudget: number;
  llmRateLimitsEnabled: boolean;
}

export interface TestLlmConnectionPayload {
  llmProvider: AiProvider | null;
  llmModel: string | null;
  llmRegion: string | null;
  llmBedrockAuthMode: BedrockAuthMode;
  llmApiKey: string | null;
  llmEndpoint: string | null;
  llmSessionToken: string | null;
  llmAwsAccessKeyId: string | null;
  llmAwsSecretAccessKey: string | null;
}

export interface TestLlmConnectionResult {
  ok: boolean;
  latencyMs: number | null;
  model: string | null;
  error: string | null;
  sample: string | null;
}

/** One LLM provider this host installed (its package is referenced and registered). */
export interface LlmProviderInfo {
  provider: AiProvider;
  requiresApiKey: boolean;
}

/** `aiEnabled` false: AI is off on this host, every provider can be stored and none is listed. */
export interface LlmProvidersResult {
  aiEnabled: boolean;
  providers: LlmProviderInfo[];
}

const ADMIN_SETTINGS_KEY = ['admin-settings'] as const;
const LLM_PROVIDERS_KEY = ['admin-settings', 'llm-providers'] as const;

export function useAdminSettingsQuery() {
  return useQuery({
    queryKey: ADMIN_SETTINGS_KEY,
    queryFn: async () =>
      unwrap<GetAdminSettingsResult>(await apiResult(beaconApi().GET('/beacon/api/admin-settings'))),
  });
}

export function useLlmProvidersQuery() {
  return useQuery({
    queryKey: LLM_PROVIDERS_KEY,
    queryFn: async () =>
      unwrap<LlmProvidersResult>(await apiResult(beaconApi().GET('/beacon/api/admin-settings/llm-providers'))),
  });
}

/** Whether the host can build `provider`. Unknown (still loading) or AI off: every provider can be picked. */
export function isProviderInstalled(catalog: LlmProvidersResult | undefined, provider: AiProvider): boolean {
  if (!catalog || !catalog.aiEnabled) return true;
  return catalog.providers.some(x => x.provider === provider);
}

/** The providers whose form has an API key field. */
const API_KEY_FIELD_PROVIDERS: ReadonlySet<AiProvider> = new Set([AiProvider.OpenAI, AiProvider.Claude, AiProvider.AzureOpenAI]);

/**
 * Whether `provider` needs an API key, as the host reports it. AI off: not required. Unknown (the list could not be
 * loaded, or the provider is not installed): required when its form has an API key field, the safer reading.
 */
export function providerRequiresApiKey(catalog: LlmProvidersResult | undefined, provider: AiProvider): boolean {
  if (catalog && !catalog.aiEnabled) return false;
  return catalog?.providers.find(x => x.provider === provider)?.requiresApiKey ?? API_KEY_FIELD_PROVIDERS.has(provider);
}

export function useUpdateAdminSettings() {
  const qc = useQueryClient();
  return useMutation(
    createSimpleMutation<UpdateAdminSettingsPayload, void>({
      qc,
      mutationFn: (values) => apiResult(beaconApi().PUT('/beacon/api/admin-settings', { body: values as never })),
      invalidate: [ADMIN_SETTINGS_KEY, ['approvals']],
      errorFallback: 'Update admin settings failed',
    }),
  );
}

export function useTestLlmConnection() {
  const qc = useQueryClient();
  return useMutation(
    createSimpleMutation<TestLlmConnectionPayload, TestLlmConnectionResult>({
      qc,
      mutationFn: async (values) =>
        unwrap<TestLlmConnectionResult>(await apiResult(beaconApi().POST('/beacon/api/admin-settings/test-llm', { body: values as never }))),
      errorFallback: 'Test LLM connection failed',
    }),
  );
}

// ─── Catalogs (presets) ───────────────────────────────────────────────

export interface ModelOption {
  id: string;
  label: string;
  hint?: string;
}

export const OPENAI_MODELS: ModelOption[] = [
  { id: 'gpt-6.2-sol', label: 'gpt-6.2-sol', hint: 'Default · balanced' },
  { id: 'gpt-6.2-astra', label: 'gpt-6.2-astra', hint: 'Flagship · highest cost' },
  { id: 'gpt-6.1-terra', label: 'gpt-6.1-terra', hint: 'Fast · efficient' },
  { id: 'gpt-6-luna', label: 'gpt-6-luna', hint: 'Fastest · cheap' },
];

export const ANTHROPIC_MODELS: ModelOption[] = [
  { id: 'claude-opus-5-5', label: 'claude-opus-5-5', hint: 'Default · flagship' },
  { id: 'claude-sonnet-5-5', label: 'claude-sonnet-5-5', hint: 'Balanced' },
  { id: 'claude-haiku-5-5', label: 'claude-haiku-5-5', hint: 'Fast · cheap' },
  { id: 'claude-fable-5-2', label: 'claude-fable-5-2', hint: 'Most capable · highest cost' },
];

// Latest Bedrock-hosted text/chat models as of 2026-11.
// Anthropic 5.x + Amazon Nova use the EU geo inference profile (eu. prefix) for cross-region
// invocation within the EU geography. Claude Fable 5.2 has no EU geo profile (global or us. only).
// DeepSeek and Mistral Large 3 don't expose a geo profile and must be invoked in-region
// (available in eu-north-1 / eu-west-2).
export const BEDROCK_MODELS: ModelOption[] = [
  { id: 'eu.anthropic.claude-opus-5-5', label: 'Claude Opus 5.5', hint: 'Flagship · 1M ctx' },
  { id: 'eu.anthropic.claude-sonnet-5-5', label: 'Claude Sonnet 5.5', hint: 'Balanced · 1M ctx · default' },
  { id: 'eu.anthropic.claude-haiku-5-5', label: 'Claude Haiku 5.5', hint: 'Fast · cheap · 1M ctx' },
  { id: 'global.anthropic.claude-fable-5-2', label: 'Claude Fable 5.2', hint: 'Most capable · global profile only (no EU geo)' },
  { id: 'eu.amazon.nova-2-lite-v1:0', label: 'Amazon Nova 2 Lite', hint: 'Multimodal · cost-efficient · 1M ctx' },
  { id: 'eu.amazon.nova-pro-v1:0', label: 'Amazon Nova Pro', hint: 'Multimodal · balanced · 300K ctx' },
  { id: 'us.meta.llama4-maverick-17b-instruct-v1:0', label: 'Llama 4 Maverick 17B', hint: 'MoE · 1M ctx · US-only geo profile' },
  { id: 'deepseek.v3.2', label: 'DeepSeek V3.2', hint: 'Open MoE · in-region only (eu-north-1, eu-west-2)' },
  { id: 'mistral.mistral-large-3-675b-instruct', label: 'Mistral Large 3', hint: '675B · 256K ctx · in-region only (eu-north-1, eu-west-2)' },
];

export const AWS_REGIONS: ModelOption[] = [
  { id: 'us-east-1', label: 'us-east-1 — N. Virginia' },
  { id: 'us-east-2', label: 'us-east-2 — Ohio' },
  { id: 'us-west-2', label: 'us-west-2 — Oregon' },
  { id: 'eu-west-1', label: 'eu-west-1 — Ireland' },
  { id: 'eu-central-1', label: 'eu-central-1 — Frankfurt' },
  { id: 'ap-southeast-1', label: 'ap-southeast-1 — Singapore' },
  { id: 'ap-northeast-1', label: 'ap-northeast-1 — Tokyo' },
];

export function modelsForProvider(provider: AiProvider | null): ModelOption[] {
  switch (provider) {
    case AiProvider.OpenAI:
      return OPENAI_MODELS;
    case AiProvider.Claude:
      return ANTHROPIC_MODELS;
    case AiProvider.Bedrock:
      return BEDROCK_MODELS;
    case AiProvider.AzureOpenAI:
      return []; // Azure uses deployment names, free-text only
    default:
      return [];
  }
}
