/**
 * Stable re-export boundary for backend enums.
 *
 * Generated from the backend OpenAPI document via `npm run codegen`.
 * Never hand-write backend enum values — re-export the generated enum here
 * and import it from '@/lib/enums' in route code.
 */
export {
  AiActorActionType,
  AiActorExecutionPhase,
  AiActorPlanStatus,
  AiActorStatus,
  AiProvider,
  AnomalyDetectionMethod,
  AnomalySensitivity,
  ApprovalStatus,
  BackgroundTaskState,
  BedrockAuthMode,
  ChangeApprovalKind,
  ChangeSource,
  DataContractRuleType,
  DataContractSeverity,
  DatabaseEngineType,
  DataSourceType,
  DocumentAudience,
  FileType,
  GroundingRecheckKind,
  KnowledgeSourceType,
  KnowledgeSuggestionKind,
  HealthStatus,
  McpDocPatchStatus,
  McpEvalFailureTag,
  McpDocPatchTarget,
  McpPatternStatus,
  McpPatternType,
  MigrationMode,
  MigrationStatus,
  NotificationStatus,
  NotificationTrigger,
  NotificationType,
  OwnedResourceKind,
  ParameterType,
  ProjectMemberSource,
  ProjectMembershipManagement,
  ProjectRole,
  QueryVersionStatus,
  TaskPriority,
  WebsiteReadMode,
} from '@/api/generated/beacon-api';
