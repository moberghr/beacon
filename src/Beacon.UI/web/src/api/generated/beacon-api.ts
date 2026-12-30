/**
 * Generated from openapi.json by `npm run codegen`. Do not edit.
 */

export interface paths {
    "/beacon/api/embed/tokens": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["IssueEmbedToken"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/embed/render": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["RenderEmbedQuery"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/embed/{publicId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetEmbedFrame"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/auth/login": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody: {
                content: {
                    "application/json": components["schemas"]["LoginRequest"];
                };
            };
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["LoginResponse"];
                    };
                };
                /** @description Bad Request */
                400: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["LoginResponse"];
                    };
                };
                /** @description Unauthorized */
                401: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content: {
                        "application/json": components["schemas"]["LoginResponse"];
                    };
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/auth/logout": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: {
            parameters: {
                query?: {
                    everywhere?: boolean;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/auth/sso/challenge": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: {
                    returnUrl?: string;
                };
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/health": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["Health"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/auth/me": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetCurrentUser"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/auth/sso": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetSsoConfig"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/auth/permissions": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetCurrentPermissions"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/csrf": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["IssueCsrfToken"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/queries/{queryId}/versions": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetQueryVersions"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/projects/{projectId}/website-sources": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["CreateWebsiteSource"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/projects/{projectId}/push-sources": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["CreatePushSource"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/push-sources/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: operations["UpdatePushSource"];
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/projects/{projectId}/knowledge-gaps": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["ReportKnowledgeGap"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/projects/{projectId}/upload-sources": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["CreateUploadSource"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/home/trends": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetHomeTrends"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/home/activity": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetHomeActivity"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/home/migration-summary": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetHomeMigrationSummary"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/home/task-summary": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetHomeTaskSummary"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/home/uptime": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetExecutionUptime"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/projects": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetProjects"];
        put?: never;
        post: operations["CreateProject"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/projects/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetProjectDetail"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/projects/repositories/{id}/token": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: operations["UpdateRepositoryToken"];
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/projects/{id}/documentation": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetProjectDocumentation"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/projects/{id}/imported-documents": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetImportedDocuments"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/projects/{id}/imported-documents/{documentId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetImportedDocument"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/projects/documentation-sections/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: operations["UpdateDocumentationSection"];
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/projects/{id}/generate-documentation": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["GenerateProjectDocumentation"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/projects/{id}/documentation-generations": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["StartProjectDocumentationGeneration"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/projects/{id}/documentation-generations/{taskId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetProjectDocumentationGeneration"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/projects/documentation/{id}/export": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["ExportProjectDocumentation"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/projects/documentation-sections/{id}/instruct": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["InstructDocumentation"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/projects/{id}/scan": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["ScanAllRepositories"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/projects/{id}/scans": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["StartRepositoryScan"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/projects/{id}/scans/{taskId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetRepositoryScan"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/projects/{id}/mcp-context": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetProjectMcpContext"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/projects/{id}/data-sources": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["LinkProjectDataSources"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/projects/{id}/data-sources/{dataSourceId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post?: never;
        delete: operations["UnlinkProjectDataSource"];
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/projects/{projectId}/members": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetProjectMembers"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/projects/{id}/member-candidates": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["SearchProjectMemberCandidates"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/projects/{id}/members/{userId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: operations["SetProjectMember"];
        post?: never;
        delete: operations["RemoveProjectMember"];
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/projects/{id}/access": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: operations["SetProjectAccessMode"];
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/query-folders": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetQueryFolders"];
        put?: never;
        post: operations["CreateQueryFolder"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/query-folders/paged": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["ListQueryFolders"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/query-folders/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: operations["UpdateQueryFolder"];
        post?: never;
        delete: operations["DeleteQueryFolder"];
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/queries/{id}/folder": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: operations["MoveQueryToFolder"];
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/queries": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetQueries"];
        put?: never;
        post: operations["CreateQuery"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/queries/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetQueryDetail"];
        put: operations["UpdateQuery"];
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/queries/{id}/lock": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["ToggleQueryLock"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/queries/{queryId}/change-history": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetQueryChangeHistory"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/queries/{id}/mcp-tool": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: operations["SetQueryMcpTool"];
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/queries/{id}/preview": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["ExecuteQueryPreview"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/queries/{id}/steps/{stepOrder}/preview": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["ExecuteStepPreview"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/query-versions/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetQueryVersionDetail"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/query-versions/diff": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["DiffQueryVersions"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/query-versions/{id}/restore": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["RestoreQueryVersion"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/approvals/pending": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetPendingApprovals"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/approvals/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetApprovalDetail"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/approvals/{id}/approve": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["ApproveQueryChange"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/approvals/{id}/reject": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["RejectQueryChange"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/approvals/changes": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetChangeApprovals"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/approvals/changes/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetChangeApprovalDetail"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/approvals/changes/{id}/approve": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["ApproveChange"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/approvals/changes/{id}/reject": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["RejectChange"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/api-keys": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetApiKeys"];
        put?: never;
        post: operations["CreateApiKey"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/api-keys/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post?: never;
        delete: operations["RevokeApiKey"];
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/api-keys/admin": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetAllApiKeys"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/api-keys/admin/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post?: never;
        delete: operations["AdminRevokeApiKey"];
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/data-quality/overview": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetDataQualityOverview"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/data-quality/overview/paged": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["ListDataQualityOverview"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/data-quality/contracts": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetDataContracts"];
        put?: never;
        post: operations["CreateDataContract"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/data-quality/contracts/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetDataContractDetail"];
        put: operations["UpdateDataContract"];
        post?: never;
        delete: operations["DeleteDataContract"];
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/data-quality/contracts/{id}/owner": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: operations["SetDataContractOwner"];
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/data-quality/contracts/{id}/evaluations": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetEvaluationHistory"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/data-quality/contracts/{id}/evaluate": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["EvaluateDataContract"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/mcp/settings": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetMcpSettings"];
        put: operations["UpdateMcpSettings"];
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/mcp/settings/locks": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetMcpDeploymentLocks"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/mcp/settings/callers": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetMcpCallerConfiguration"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/mcp/settings/callers/grants": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetMcpCallerGrants"];
        put: operations["UpdateMcpCallerGrants"];
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/mcp/host-tools": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetHostTools"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/mcp/projects/{projectId}/settings": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetMcpProjectSettings"];
        put: operations["UpdateMcpProjectSettings"];
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/mcp/learned-patterns": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetLearnedPatterns"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/mcp/learned-patterns/{id}/status": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: operations["UpdatePatternStatus"];
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/mcp/documentation-patches": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetDocumentationPatches"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/mcp/documentation-patches/{id}/apply": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["ApplyDocumentationPatch"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/mcp/documentation-patches/{id}/reject": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["RejectDocumentationPatch"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/mcp/tools": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetMcpTools"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/mcp/overview": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetMcpOverview"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/mcp/overview/saved-queries": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetMcpOverviewSavedQueries"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/mcp/tools/run": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["RunMcpTool"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/mcp/learning-stats": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetLearningStats"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/mcp/audit": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetMcpAuditLogs"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/eval/golden/promote": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["PromoteSignalToGolden"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/eval/feedback": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetQueryFeedback"];
        put?: never;
        post: operations["RecordQueryFeedback"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/eval/golden": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetGoldenCases"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/eval/golden/paged": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["ListGoldenCases"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/eval/golden/candidates": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetGoldenCandidates"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/eval/grounding/recheck": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["RecheckGrounding"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/eval/golden/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: operations["UpdateGoldenCase"];
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/eval/runs": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetEvalRuns"];
        put?: never;
        post: operations["RunEval"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/eval/runs/{runId}/results": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetEvalResults"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/eval/runs/{runId}/results/paged": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["ListEvalResults"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/glossary": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetGlossaryTerms"];
        put?: never;
        post: operations["CreateGlossaryTerm"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/glossary/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: operations["UpdateGlossaryTerm"];
        post?: never;
        delete: operations["DeleteGlossaryTerm"];
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/glossary/paged": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["ListGlossaryTerms"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/ai-actors": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetAiActorList"];
        put?: never;
        post: operations["CreateAiActor"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/ai-actors/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetAiActorDetails"];
        put?: never;
        post?: never;
        delete: operations["ArchiveAiActor"];
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/ai-actors/{id}/think": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["ExecuteAiActorThinkCycle"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/ai-actors/{id}/think-tasks": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["StartAiActorThink"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/ai-actors/{id}/think-tasks/{taskId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetAiActorThinkTask"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/ai-actors/{id}/pause": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["PauseAiActor"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/ai-actors/{id}/resume": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["ResumeAiActor"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/ai-actors/{id}/refine": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["RefineAiActor"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/ai-actors/{id}/owner": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: operations["SetAiActorOwner"];
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/ai-actors/{id}/pending-plans": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetPendingPlans"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/ai-actors/pending-plans/count": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetPendingPlanCount"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/ai-actors/plans/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetAiActorPlan"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/ai-actors/plans/{id}/approve": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["ApproveAiActorPlan"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/ai-actors/plans/{id}/reject": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["RejectAiActorPlan"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/ai-actors/plans/{id}/request-revision": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["RequestPlanRevision"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/notifications": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetNotifications"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/notifications/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetNotificationDetail"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/control-tower/statistics": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetControlTowerStatistics"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/control-tower/health": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetControlTowerHealth"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/control-tower/subscriptions/{id}/detail": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetControlTowerSubscriptionDetail"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/migrations/jobs": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetMigrationJobs"];
        put?: never;
        post: operations["CreateMigrationJob"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/migrations/jobs/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetMigrationJob"];
        put?: never;
        post?: never;
        delete: operations["DeleteMigrationJob"];
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/migrations/jobs/{id}/run": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["RunMigrationJob"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/migrations/jobs/{id}/runs": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["StartMigrationJobRun"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/migrations/jobs/{id}/runs/{taskId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetMigrationJobRun"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/migrations/executions": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetMigrationExecutions"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/embed-grants": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["ListEmbedGrants"];
        put?: never;
        post: operations["CreateEmbedGrant"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/embed-grants/{id}/revoke": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["RevokeEmbedGrant"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/projects/{projectId}/knowledge-sources": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetKnowledgeSources"];
        put?: never;
        post: operations["CreateKnowledgeSource"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/knowledge-sources/{id}/enabled": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: operations["SetKnowledgeSourceState"];
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/knowledge-sources/{id}/audience": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: operations["SetKnowledgeSourceAudience"];
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/knowledge-sources/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: operations["UpdateKnowledgeSource"];
        post?: never;
        delete: operations["RemoveKnowledgeSource"];
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/knowledge-sources/{id}/test": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["TestKnowledgeSource"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/knowledge-sources/{id}/syncs": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["StartKnowledgeSourceSync"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/knowledge-sources/{id}/syncs/{taskId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetKnowledgeSourceSync"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/website-sources/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: operations["UpdateWebsiteSource"];
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/website-sources/{id}/test": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["TestWebsiteSource"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/projects/{projectId}/documents/{sourceKey}/{path}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: operations["PushDocument"];
        post?: never;
        delete: operations["ArchivePushedDocument"];
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/projects/{projectId}/question-answers": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetQuestionAnswers"];
        put?: never;
        post: operations["CreateQuestionAnswer"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/projects/{projectId}/question-answers/{documentId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: operations["UpdateQuestionAnswer"];
        post?: never;
        delete: operations["DeleteQuestionAnswer"];
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/projects/{projectId}/knowledge-suggestions": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetKnowledgeSuggestions"];
        put?: never;
        post: operations["SuggestQuestionAnswer"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/projects/{projectId}/knowledge-suggestions/{suggestionId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: operations["UpdateKnowledgeSuggestion"];
        post?: never;
        delete: operations["DismissKnowledgeSuggestion"];
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/projects/{projectId}/knowledge-suggestions/{suggestionId}/accept": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["AcceptKnowledgeSuggestion"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/upload-sources/{id}/uploads": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["UploadDocument"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/upload-sources/{id}/uploads/{taskId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetDocumentUpload"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/upload-sources/{knowledgeSourceId}/documents": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetUploadedDocuments"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/upload-sources/{id}/documents/{documentId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post?: never;
        delete: operations["DeleteUploadedDocument"];
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/recipients": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetRecipients"];
        put?: never;
        post: operations["CreateRecipient"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/recipients/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: operations["UpdateRecipient"];
        post?: never;
        delete: operations["DeleteRecipient"];
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/subscriptions": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetSubscriptions"];
        put?: never;
        post: operations["CreateSubscription"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/subscriptions/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetSubscriptionDetail"];
        put?: never;
        post?: never;
        delete: operations["DeleteSubscription"];
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/subscriptions/{id}/reactivate": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["ReactivateSubscription"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/subscriptions/{id}/sla": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["SetSubscriptionSla"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/subscriptions/{id}/execute": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["TestSubscription"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/subscriptions/{id}/recipients": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["AddSubscriptionRecipients"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/subscriptions/{id}/recipients/{recipientId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post?: never;
        delete: operations["RemoveSubscriptionRecipient"];
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/subscriptions/{id}/anomaly-chart": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetSubscriptionAnomalyChart"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/subscriptions/{id}/owner": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: operations["SetSubscriptionOwner"];
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/data-sources": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetDataSources"];
        put?: never;
        post: operations["CreateDataSource"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/data-sources/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetDataSource"];
        put: operations["UpdateDataSource"];
        post?: never;
        delete: operations["DeleteDataSource"];
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/data-sources/test-connection": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["TestDataSourceConnection"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/data-sources/{id}/metadata": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetDataSourceMetadata"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/data-sources/{id}/refresh-metadata": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["RefreshDataSourceMetadata"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/data-sources/{id}/metadata-refreshes": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["StartDataSourceMetadataRefresh"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/data-sources/{id}/metadata-refreshes/{taskId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetDataSourceMetadataRefresh"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/data-sources/{dataSourceId}/description-items": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetDescriptionItems"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/data-sources/{dataSourceId}/tables/describe": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["DescribeTableColumns"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/data-sources/{id}/enabled": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: operations["SetDataSourceEnabled"];
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/data-sources/{id}/migration-writes": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: operations["SetDataSourceMigrationWrites"];
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/data-sources/{dataSourceId}/relationships": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetSchemaRelationships"];
        put?: never;
        post: operations["CreateSchemaRelationship"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/data-sources/{dataSourceId}/relationships/{relationshipId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: operations["UpdateSchemaRelationship"];
        post?: never;
        delete: operations["DeleteSchemaRelationship"];
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/data-sources/{dataSourceId}/relationships/{relationshipId}/verify": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["VerifySchemaRelationship"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/data-sources/{dataSourceId}/relationships/discover-preview": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["PreviewSchemaRelationshipDiscovery"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/data-sources/{dataSourceId}/schema-health": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetSchemaHealth"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/admin-settings": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetAdminSettings"];
        put: operations["UpdateAdminSettings"];
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/admin-settings/llm-providers": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetLlmProviders"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/admin-settings/test-llm": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["TestLlmConnection"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/user-settings": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetUserSettings"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/user-settings/change-password": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["ChangeOwnPassword"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/tasks": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetTasks"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/tasks/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetTaskDetail"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/tasks/{id}/resolve": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["ResolveTask"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/tasks/{id}/executions": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetTaskExecutions"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/tasks/{id}/related": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetTaskRelated"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/tasks/{id}/result-history": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetTaskResultHistory"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/tasks/{id}/comments": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetTaskComments"];
        put?: never;
        post: operations["AddTaskComment"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/tasks/{id}/assign": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["AssignTask"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/tasks/{id}/snooze": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["SnoozeTask"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/tasks/{id}/priority": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["SetTaskPriority"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/tasks/{id}/watch": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["WatchTask"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/tasks/{id}/unwatch": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["UnwatchTask"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/users": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetUsers"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/users/roles": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetRoles"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/users/internal": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["CreateInternalUser"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/users/external": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["CreateExternalUser"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/users/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: operations["UpdateUser"];
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/users/{id}/toggle-enabled": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["ToggleUserEnabled"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/users/{id}/roles": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put: operations["SetUserRoles"];
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/users/{id}/owned-resources": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetUserOwnedResources"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/users/{id}/sign-out-everywhere": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["SignUserOutEverywhere"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/security-audit": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetSecurityAuditEvents"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/security-audit/verify": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["VerifySecurityAudit"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/execution-log": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["GetExecutionLog"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/execution-log/export": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: operations["ExportExecutionLog"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/setup/status": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/setup/superadmin": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post: operations["CreateSuperAdmin"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/beacon/api/setup/roles": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get: {
            parameters: {
                query?: never;
                header?: never;
                path?: never;
                cookie?: never;
            };
            requestBody?: never;
            responses: {
                /** @description OK */
                200: {
                    headers: {
                        [name: string]: unknown;
                    };
                    content?: never;
                };
            };
        };
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
}
export type webhooks = Record<string, never>;
export interface components {
    schemas: {
        AddSubscriptionRecipientsBody: {
            recipientIds: number[];
        };
        AddTaskCommentBody: {
            content: string;
        };
        AddTaskCommentResult: {
            /** Format: int32 */
            id: number;
        };
        AdminApiKeyEntry: {
            /** Format: int32 */
            id: number;
            name: string;
            prefix: string;
            scopes: string[];
            allowedProjectIds: null | number[];
            /** Format: date-time */
            createdAt: string;
            /** Format: date-time */
            lastUsedAt: null | string;
            /** Format: date-time */
            expiresAt: null | string;
            /** Format: date-time */
            revokedAt: null | string;
            isActive: boolean;
            /** Format: int32 */
            userId: null | number;
            userName: null | string;
            canRevoke: boolean;
            maxDocumentAudience?: components["schemas"]["DocumentAudience"];
        };
        AdminRoleGrantView: {
            /** Format: int32 */
            userId?: number;
            /** Format: int32 */
            roleId?: number;
            roleName?: string;
        };
        AdminSettingHistoryEntry: {
            settingKey: string;
            oldValue: null | string;
            newValue: null | string;
            /** Format: date-time */
            changedAt: string;
            changedByUserId: null | string;
        };
        AdminSettingsView: {
            baseUrl: null | string;
            llmProvider: null | components["schemas"]["AiProvider"];
            llmApiKeySet: boolean;
            llmEndpointSet: boolean;
            llmRegion: null | string;
            llmSessionTokenSet: boolean;
            llmAwsAccessKeyIdSet: boolean;
            llmAwsSecretAccessKeySet: boolean;
            llmBedrockAuthMode: components["schemas"]["BedrockAuthMode"];
            llmModel: null | string;
            llmFastModel: null | string;
            /** Format: int32 */
            llmMaxConcurrentRequests: number;
            /** Format: int32 */
            llmTokensPerMinute: number;
            /** Format: int32 */
            llmRequestsPerMinute: number;
            /** Format: double */
            llmMonthlyBudget: number;
            llmRateLimitsEnabled?: boolean;
        };
        /** @enum {integer} */
        AiActorActionType: AiActorActionType;
        AiActorExecutionInfo: {
            /** Format: int32 */
            executionId?: number;
            phase?: components["schemas"]["AiActorExecutionPhase"];
            /** Format: date-time */
            startedAt?: string;
            /** Format: date-time */
            completedAt?: null | string;
            /** Format: int32 */
            queriesCreated?: number;
            /** Format: int32 */
            subscriptionsCreated?: number;
            /** Format: int32 */
            tokensUsed?: number;
            /** Format: double */
            estimatedCost?: number;
            decisionSummary?: null | string;
            errorMessage?: null | string;
        };
        /** @enum {integer} */
        AiActorExecutionPhase: AiActorExecutionPhase;
        AiActorListItem: {
            /** Format: int32 */
            actorId?: number;
            name?: string;
            instructions?: string;
            /** Format: int32 */
            dataSourceId?: number;
            dataSourceName?: string;
            status?: components["schemas"]["AiActorStatus"];
            /** Format: int32 */
            thinkCount?: number;
            /** Format: date-time */
            lastThinkTime?: null | string;
            /** Format: double */
            totalCost?: number;
            /** Format: date-time */
            createdTime?: string;
        };
        AiActorPlanDecisionBody: {
            comment: null | string;
        };
        AiActorPlanRejectBody: {
            reason: string;
        };
        AiActorPlanRevisionBody: {
            feedback: string;
        };
        /** @enum {integer} */
        AiActorPlanStatus: AiActorPlanStatus;
        AiActorQueryInfo: {
            /** Format: int32 */
            queryId?: number;
            name?: string;
            description?: null | string;
            /** Format: int32 */
            subscriptionCount?: number;
            isLocked?: boolean;
            /** Format: date-time */
            lockedAt?: null | string;
            /** Format: date-time */
            createdTime?: string;
        };
        /** @enum {integer} */
        AiActorStatus: AiActorStatus;
        AiActorSubscriptionInfo: {
            /** Format: int32 */
            subscriptionId?: number;
            /** Format: int32 */
            queryId?: number;
            queryName?: string;
            cronExpression?: string;
            notificationTrigger?: components["schemas"]["NotificationTrigger"];
            /** Format: date-time */
            createdTime?: string;
        };
        /** @enum {integer} */
        AiProvider: AiProvider;
        AnomalyChartPointDto: {
            /** Format: date-time */
            dateTime: string;
            /** Format: double */
            resultCount: number;
            isAnomaly: boolean;
            notificationSent: boolean;
            anomalySeverity: null | string;
            /** Format: int32 */
            queryExecutionHistoryId: null | number;
        };
        /** @enum {integer} */
        AnomalyDetectionMethod: AnomalyDetectionMethod;
        /** @enum {integer} */
        AnomalySensitivity: AnomalySensitivity;
        AnomalySparklinePoint: {
            /** Format: date-time */
            date?: string;
            /** Format: int32 */
            anomalyCount?: number;
        };
        ApiKeyEntry: {
            /** Format: int32 */
            id: number;
            name: string;
            prefix: string;
            scopes: string[];
            /** Format: date-time */
            createdAt: string;
            /** Format: date-time */
            lastUsedAt: null | string;
            /** Format: date-time */
            expiresAt: null | string;
            isActive: boolean;
            allowedProjectIds?: null | number[];
            maxDocumentAudience?: components["schemas"]["DocumentAudience"];
        };
        ApprovalRequestDetail: {
            /** Format: int32 */
            id?: number;
            /** Format: int32 */
            queryId?: number;
            queryName?: string;
            /** Format: int32 */
            queryVersionId?: number;
            status?: components["schemas"]["ApprovalStatus"];
            requestedByUserId?: null | string;
            requestedByUserName?: null | string;
            reviewedByUserName?: null | string;
            /** Format: int32 */
            reviewedByBeaconUserId?: null | number;
            /** Format: date-time */
            reviewedAt?: null | string;
            reviewComment?: null | string;
            changeSummary?: null | string;
            /** Format: date-time */
            createdTime?: string;
            proposedVersion?: components["schemas"]["QueryVersionDetail"];
            currentActiveVersion?: null | components["schemas"]["QueryVersionDetail"];
            autoDiff?: null | components["schemas"]["QueryVersionDiff"];
            contentHash?: null | string;
            isOwnRequest?: boolean;
            mayApprove?: boolean;
            approveBlockedReason?: null | string;
            isStale?: boolean;
        };
        ApprovalRequestSummary: {
            /** Format: int32 */
            id?: number;
            /** Format: int32 */
            queryId?: number;
            queryName?: string;
            /** Format: int32 */
            versionNumber?: number;
            status?: components["schemas"]["ApprovalStatus"];
            requestedByUserName?: null | string;
            /** Format: date-time */
            createdTime?: string;
            changeSummary?: null | string;
        };
        /** @enum {integer} */
        ApprovalStatus: ApprovalStatus;
        ApproveAiActorPlanResult: {
            success?: boolean;
            /** Format: int32 */
            executionId?: null | number;
            decisionSummary?: null | string;
            /** Format: int32 */
            queriesCreated?: number;
            /** Format: int32 */
            queriesRefined?: number;
            /** Format: int32 */
            subscriptionsCreated?: number;
            /** Format: int32 */
            tokensUsed?: number;
            /** Format: double */
            estimatedCost?: number;
            duration?: null | string;
            errorMessage?: null | string;
        };
        ApproveRejectRequest: {
            comment: null | string;
            expectedContentHash?: null | string;
        };
        ArchiveAiActorResult: {
            success?: boolean;
            /** Format: int32 */
            actorId?: number;
        };
        AssignTaskBody: {
            assigneeUserId: null | string;
        };
        /** @enum {integer} */
        BackgroundTaskState: BackgroundTaskState;
        BackgroundTaskStatus: {
            /** Format: int32 */
            taskId: number;
            jobId: null | string;
            state: components["schemas"]["BackgroundTaskState"];
            /** Format: date-time */
            createdTime: string;
            /** Format: date-time */
            startedTime: null | string;
            /** Format: date-time */
            finishedTime: null | string;
            failureCode: null | string;
            /** Format: int32 */
            warningCount: null | number;
        };
        BackgroundTaskTicket: {
            /** Format: int32 */
            taskId: number;
            jobId: null | string;
            state: components["schemas"]["BackgroundTaskState"];
        };
        /** @enum {integer} */
        BedrockAuthMode: BedrockAuthMode;
        BuildInfoResponse: {
            version: string;
            commit: null | string;
        };
        ChangeApprovalDetail: {
            /** Format: int32 */
            id?: number;
            kind?: components["schemas"]["ChangeApprovalKind"];
            /** Format: int32 */
            resourceId?: number;
            resourceName?: string;
            resourceExists?: boolean;
            status?: components["schemas"]["ApprovalStatus"];
            requestedByUserName?: null | string;
            reviewedByUserName?: null | string;
            /** Format: int32 */
            reviewedByBeaconUserId?: null | number;
            /** Format: date-time */
            reviewedAt?: null | string;
            reviewComment?: null | string;
            changeSummary?: null | string;
            /** Format: date-time */
            createdTime?: string;
            previousMigrationJob?: null | components["schemas"]["MigrationJobDefinitionView"];
            proposedMigrationJob?: null | components["schemas"]["MigrationJobDefinitionView"];
            previousCustomSqlRules?: null | components["schemas"]["CustomSqlRulesView"];
            proposedCustomSqlRules?: null | components["schemas"]["CustomSqlRulesView"];
            previousRecipientDestination?: null | components["schemas"]["RecipientDestinationView"];
            proposedRecipientDestination?: null | components["schemas"]["RecipientDestinationView"];
            previousDataSourceConnection?: null | components["schemas"]["DataSourceConnectionView"];
            proposedDataSourceConnection?: null | components["schemas"]["DataSourceConnectionView"];
            previousLlmConnection?: null | components["schemas"]["LlmConnectionView"];
            proposedLlmConnection?: null | components["schemas"]["LlmConnectionView"];
            proposedAdminRoleGrant?: null | components["schemas"]["AdminRoleGrantView"];
            currentProjects?: components["schemas"]["ChangeApprovalProject"][];
            payloadHash?: string;
            isOwnRequest?: boolean;
            mayApprove?: boolean;
            approveBlockedReason?: null | string;
            isStale?: boolean;
            changeHiddenByMask?: boolean;
            commentRequiredToApprove?: boolean;
        };
        /** @enum {integer} */
        ChangeApprovalKind: ChangeApprovalKind;
        ChangeApprovalOutcome: {
            /** Format: int32 */
            requestId?: number;
            status?: components["schemas"]["ApprovalStatus"];
            comment?: null | string;
            /** Format: date-time */
            decidedAt?: null | string;
        };
        ChangeApprovalProject: {
            /** Format: int32 */
            id?: number;
            name?: string;
        };
        ChangeApprovalSummary: {
            /** Format: int32 */
            id?: number;
            kind?: components["schemas"]["ChangeApprovalKind"];
            /** Format: int32 */
            resourceId?: number;
            resourceName?: string;
            status?: components["schemas"]["ApprovalStatus"];
            requestedByUserName?: null | string;
            /** Format: date-time */
            createdTime?: string;
            changeSummary?: null | string;
        };
        ChangeDecisionRequest: {
            comment: null | string;
            expectedPayloadHash?: null | string;
        };
        ChangeOwnPasswordCommand: {
            currentPassword: string;
            newPassword: string;
        };
        /** @enum {integer} */
        ChangeSource: ChangeSource;
        ColumnForeignKeyReference: {
            constraintName: null | string;
            targetSchema: null | string;
            targetTable: string;
            targetColumn: string;
        };
        ColumnMetadataDto: {
            columnName: string;
            dataType: string;
            isNullable: boolean;
            isPrimaryKey: boolean;
            isForeignKey: boolean;
            /** Format: int32 */
            ordinalPosition: number;
            foreignKeyTable: null | string;
            foreignKeyColumn: null | string;
            defaultValue: null | string;
            /** Format: int32 */
            maxLength: null | number;
            description: null | string;
            sampleValues?: null | string[];
            foreignKeySchema?: null | string;
            foreignKeyConstraintName?: null | string;
            /** @default false */
            sampleValuesComplete?: boolean;
            foreignKeys?: null | components["schemas"]["ColumnForeignKeyReference"][];
        };
        ControlTowerAnomaly: {
            /** Format: int32 */
            anomalyId?: number;
            /** Format: date-time */
            detectedTime?: string;
            severity?: string;
            /** Format: double */
            currentValue?: number;
            explanation?: null | string;
            acknowledged?: boolean;
        };
        ControlTowerExecutionItem: {
            /** Format: int32 */
            executionId?: number;
            /** Format: date-time */
            createdTime?: string;
            notificationStatus?: components["schemas"]["NotificationStatus"];
            /** Format: int32 */
            resultCount?: number;
            /** Format: double */
            executionTimeMs?: number;
            errorMessage?: null | string;
        };
        ControlTowerOpenTask: {
            /** Format: int32 */
            taskId?: number;
            /** Format: date-time */
            createdTime?: string;
            /** Format: date-time */
            snoozedUntil?: null | string;
            /** Format: int32 */
            latestResultCount?: number;
            priority?: components["schemas"]["TaskPriority"];
            assigneeUserId?: null | string;
        };
        ControlTowerStatistics: {
            /** Format: int32 */
            totalSubscriptions?: number;
            /** Format: int32 */
            healthySubscriptions?: number;
            /** Format: int32 */
            warningSubscriptions?: number;
            /** Format: int32 */
            criticalSubscriptions?: number;
            /** Format: int32 */
            stalledSubscriptions?: number;
            /** Format: int32 */
            totalUnresolvedTasks?: number;
            /** Format: int32 */
            totalAnomalies30Days?: number;
            /** Format: double */
            overallSuccessRate?: number;
            /** Format: int32 */
            timeRangeDays?: number;
            /** Format: int32 */
            ownerNotAuthorizedContracts?: number;
        };
        ControlTowerSubscriptionDetail: {
            /** Format: int32 */
            subscriptionId?: number;
            queryName?: string;
            /** Format: int32 */
            queryId?: number;
            folderPath?: null | string;
            cronExpression?: string;
            /** Format: int32 */
            timeRangeDays?: number;
            recentExecutions?: components["schemas"]["ControlTowerExecutionItem"][];
            openTasks?: components["schemas"]["ControlTowerOpenTask"][];
            recentAnomalies?: components["schemas"]["ControlTowerAnomaly"][];
        };
        ControlTowerSubscriptionHealthData: {
            /** Format: int32 */
            subscriptionId?: number;
            queryName?: string;
            dataSourceName?: null | string;
            folderPath?: null | string;
            healthStatus?: components["schemas"]["HealthStatus"];
            /** Format: int32 */
            totalExecutions?: number;
            /** Format: int32 */
            successfulExecutions?: number;
            /** Format: int32 */
            failedExecutions?: number;
            /** Format: double */
            successRate?: number;
            /** Format: date-time */
            lastExecutionTime?: null | string;
            lastExecutionStatus?: null | components["schemas"]["NotificationStatus"];
            /** Format: int32 */
            lastResultCount?: null | number;
            ownerNotAuthorized?: boolean;
            notApproved?: boolean;
            /** Format: int32 */
            unresolvedTaskCount?: number;
            /** Format: int32 */
            totalTaskCount?: number;
            /** Format: int32 */
            anomalyCount30Days?: number;
            anomalySparkline?: components["schemas"]["AnomalySparklinePoint"][];
            isActive?: boolean;
            createTasks?: boolean;
            storeResults?: boolean;
            hasAnomalyDetection?: boolean;
            /** Format: int32 */
            aiActorId?: null | number;
            aiActorName?: null | string;
        };
        CreateAiActorCommand: {
            name: string;
            instructions: string;
            /** Format: int32 */
            dataSourceId: number;
            additionalContext?: null | string;
            /** Format: int32 */
            maxQueries?: null | number;
            /** Format: int32 */
            maxSubscriptionsPerQuery?: null | number;
            defaultRecipientIds?: null | number[];
            activateImmediately?: null | boolean;
            requiresApproval?: null | boolean;
        };
        CreateAiActorResult: {
            /** Format: int32 */
            actorId?: number;
            name?: string;
            status?: components["schemas"]["AiActorStatus"];
            /** Format: int32 */
            dataSourceId?: number;
            requiresApproval?: boolean;
            /** Format: date-time */
            createdTime?: string;
        };
        CreateApiKeyCommand: {
            name: string;
            scopes: string[];
            allowedProjectIds: null | number[];
            /** Format: date-time */
            expiresAt: null | string;
            maxDocumentAudience?: components["schemas"]["DocumentAudience"];
        };
        CreateApiKeyResult: {
            plainTextKey: string;
        };
        CreateDataContractCommand: {
            /** Format: int32 */
            dataSourceId: number;
            schemaName: string;
            tableName: string;
            name: string;
            description: null | string;
            cronExpression: string;
            isEnabled: boolean;
            alertOnFailure: boolean;
            /** Format: int32 */
            failureThresholdScore: number;
            rules: components["schemas"]["DataContractRuleData"][];
            recipientIds?: null | number[];
        };
        CreateDataContractResult: {
            /** Format: int32 */
            dataContractId?: number;
            awaitingApproval?: boolean;
            message?: null | string;
        };
        CreateDataSourceCommand: {
            name: string;
            dataSourceType: components["schemas"]["DataSourceType"];
            databaseEngineType: null | components["schemas"]["DatabaseEngineType"];
            connectionString: string;
            metadataLoadingEnabled: boolean;
            /** Format: int32 */
            metadataMaxTables: number;
            /** Format: int32 */
            metadataMaxColumnsPerTable: number;
            metadataLoadTableNamesOnly: boolean;
            metadataExcludeSchemas: null | string[];
            metadataIncludeSchemas: null | string[];
            projectIds?: null | number[];
        };
        CreateDataSourceResult: {
            success: boolean;
            message: string;
            awaitingApproval?: boolean;
        };
        CreateEmbedGrantBody: {
            /** Format: int32 */
            projectId: number;
            /** Format: int32 */
            queryId: number;
            name: string;
            allowedOrigins: null | string[];
            /** Format: int32 */
            expiresInDays: number;
            fixedParameters: null | {
                [key: string]: string;
            };
            lockedParameters: null | string[];
        };
        CreateEmbedGrantResult: {
            /** Format: int32 */
            id: number;
            publicId: string;
            secret: string;
            /** Format: int32 */
            queryVersionId: number;
            /** Format: int32 */
            versionNumber: number;
            /** Format: date-time */
            expiresTime: string;
            allowedOrigins: string[];
            lockedParameters: string[];
        };
        CreateExternalUserCommand: {
            externalId: string;
            userName: string;
            email: null | string;
            displayName: null | string;
            roleIds: number[];
        };
        CreateGlossaryTermBody: {
            /** Format: int32 */
            projectId: number;
            /** Format: int32 */
            dataSourceId: null | number;
            term: string;
            synonyms: null | string;
            definition: string;
            targetSchema: null | string;
            targetTable: null | string;
            targetColumn: null | string;
            metricExpression: null | string;
        };
        CreateGlossaryTermResult: {
            /** Format: int32 */
            id: number;
        };
        CreateInternalUserCommand: {
            userName: string;
            email: null | string;
            displayName: null | string;
            password: string;
            roleIds: number[];
        };
        CreateKnowledgeSourceResult: {
            /** Format: int32 */
            knowledgeSourceId: number;
        };
        CreateMigrationJobCommand: {
            name: string;
            description: string;
            /** Format: int32 */
            dataSourceId: number;
            queryText: string;
            /** Format: int32 */
            destinationDataSourceId: number;
            destinationTable: string;
            mode?: components["schemas"]["MigrationMode"];
            /** @default true */
            isEnabled?: boolean;
            schedule?: null | string;
            /**
             * Format: int32
             * @default 3
             */
            maxRetries?: number;
            /**
             * Format: int32
             * @default 30
             */
            timeoutMinutes?: number;
            /** @default true */
            validateBeforeExecution?: boolean;
            transformationScript?: null | string;
        };
        CreateMigrationJobResult: {
            /** Format: int32 */
            migrationJobId: number;
            success: boolean;
            errorMessage: null | string;
            awaitingApproval?: boolean;
            message?: null | string;
        };
        CreateProjectCommand: {
            name: string;
            description: null | string;
            dataSourceIds: null | number[];
            repositoryUrls: null | string[];
            accessToken?: null | string;
        };
        CreateProjectResult: {
            /** Format: int32 */
            projectId: number;
            requiresMembership: boolean;
        };
        CreatePushSourceBody: {
            name: string;
            key: string;
            apiKeyIds?: null | number[];
        };
        CreatePushSourceResult: {
            /** Format: int32 */
            knowledgeSourceId: number;
        };
        CreateQueryBody: {
            name: string;
            description: null | string;
        };
        CreateQueryFolderCommand: {
            name: string;
            description: null | string;
            /** Format: int32 */
            parentFolderId: null | number;
        };
        CreateQueryFolderResult: {
            /** Format: int32 */
            folderId?: number;
            path?: string;
        };
        CreateQueryResult: {
            /** Format: int32 */
            queryId: number;
        };
        CreateRecipientCommand: {
            name: string;
            description: null | string;
            destination: string;
            /** Format: int32 */
            notificationType: number;
            headersJson: null | string;
            bodyTemplate: null | string;
        };
        CreateRecipientResult: {
            /** Format: int32 */
            id: number;
            awaitingApproval?: boolean;
            message?: null | string;
        };
        CreateSchemaRelationshipBody: {
            sourceSchema: string;
            sourceTable: string;
            sourceColumn: string;
            targetSchema: string;
            targetTable: string;
            targetColumn: string;
            label: null | string;
            cardinality: components["schemas"]["SchemaRelationshipCardinality"];
        };
        CreateSchemaRelationshipResult: {
            /** Format: int32 */
            id: number;
            isVerified: boolean;
        };
        CreateSubscriptionAnomalyConfig: {
            detectionMethod: components["schemas"]["AnomalyDetectionMethod"];
            sensitivity: components["schemas"]["AnomalySensitivity"];
            /** Format: int32 */
            lookbackDays: number;
            /** Format: int32 */
            minimumDataPoints: number;
            alertOnIncrease: boolean;
            alertOnDecrease: boolean;
        };
        CreateSubscriptionCommand: {
            /** Format: int32 */
            queryId: number;
            cronExpression: string;
            recipientIds: number[];
            /** Format: int32 */
            maxRows: null | number;
            /** Format: int32 */
            timeoutSeconds: null | number;
            includeAttachment: boolean;
            showQuery: boolean;
            storeResults: boolean;
            createTasks: boolean;
            notificationTrigger: components["schemas"]["NotificationTrigger"];
            /** Format: int32 */
            minimumRowCount: null | number;
            resultAttachmentType: null | components["schemas"]["FileType"];
            parameters: null | components["schemas"]["CreateSubscriptionParameter"][];
            anomalyConfig: null | components["schemas"]["CreateSubscriptionAnomalyConfig"];
        };
        CreateSubscriptionParameter: {
            queryPlaceholder: string;
            value: string;
        };
        CreateSubscriptionResult: {
            success: boolean;
            message: null | string;
        };
        CreateSuperAdminRequest: {
            userName: string;
            email?: null | string;
            displayName?: null | string;
            password: string;
            confirmPassword: string;
            setupToken?: null | string;
        };
        CreateUploadSourceBody: {
            name: string;
        };
        CreateUploadSourceResult: {
            /** Format: int32 */
            knowledgeSourceId: number;
        };
        CreateWebsiteSourceResult: {
            /** Format: int32 */
            knowledgeSourceId: number;
        };
        CurrentPermissionsResponse: {
            canRead: boolean;
            canWrite: boolean;
            isAdmin: boolean;
            permissions: string[];
            migrationsEnabled: boolean;
            /** @default false */
            gatewayMode?: boolean;
            /** @default false */
            embedEnabled?: boolean;
            /** @default false */
            knowledgeSourcesEnabled?: boolean;
            build?: null | components["schemas"]["BuildInfoResponse"];
            /** @default false */
            pushSourcesEnabled?: boolean;
            /** @default false */
            questionAnswersEnabled?: boolean;
            /** @default false */
            uploadSourcesEnabled?: boolean;
            /** @default false */
            knowledgeSuggestionsEnabled?: boolean;
            /** @default false */
            websiteSourcesEnabled?: boolean;
        };
        CurrentUserResponse: {
            userId: null | string;
            userName: null | string;
            displayName: null | string;
            email: null | string;
            isAuthenticated: boolean;
            roles: string[];
            realtimeEnabled: boolean;
            externalLogin: null | components["schemas"]["ExternalLoginResponse"];
            /** @default false */
            signOutEverywhereEnabled?: boolean;
            /** @default false */
            gatewayMode?: boolean;
        };
        CustomSqlRulesView: {
            /** Format: int32 */
            dataSourceId?: number;
            dataSourceName?: null | string;
            rules?: components["schemas"]["CustomSqlRuleView"][];
        };
        CustomSqlRuleView: {
            name?: string;
            sql?: string;
            awaitsApproval?: boolean;
        };
        /** @enum {integer} */
        DatabaseEngineType: DatabaseEngineType;
        DatabaseMetadataSnapshot: {
            /** Format: int32 */
            dataSourceId: number;
            databaseEngineType: null | components["schemas"]["DatabaseEngineType"];
            tables: components["schemas"]["TableMetadataDto"][];
            /** Format: date-time */
            refreshedAt: string;
            /** Format: int32 */
            skippedNameCount?: number;
        };
        DataContractData: {
            /** Format: int32 */
            id?: number;
            /** Format: int32 */
            dataSourceId?: number;
            dataSourceName?: string;
            schemaName?: string;
            tableName?: string;
            name?: string;
            description?: null | string;
            cronExpression?: string;
            isEnabled?: boolean;
            hasOwner?: boolean;
            ownerDisplayName?: null | string;
            ownerNotAuthorized?: boolean;
            alertOnFailure?: boolean;
            /** Format: int32 */
            failureThresholdScore?: number;
            /** Format: date-time */
            createdTime?: string;
            /** Format: double */
            latestScore?: null | number;
            rules?: components["schemas"]["DataContractRuleData"][];
            recipients?: components["schemas"]["DataContractRecipientData"][];
            /** Format: int32 */
            pendingApprovalRequestId?: null | number;
            lastApprovalDecision?: null | components["schemas"]["ChangeApprovalOutcome"];
        };
        DataContractRecipientData: {
            /** Format: int32 */
            id?: number;
            name?: string;
            destination?: null | string;
            notificationType?: components["schemas"]["NotificationType"];
        };
        DataContractRuleData: {
            /** Format: int32 */
            id?: number;
            name?: string;
            description?: null | string;
            ruleType?: components["schemas"]["DataContractRuleType"];
            columnName?: null | string;
            configuration?: string;
            severity?: components["schemas"]["DataContractSeverity"];
            /** Format: double */
            weight?: number;
            isEnabled?: boolean;
            awaitingApproval?: boolean;
        };
        /** @enum {integer} */
        DataContractRuleType: DataContractRuleType;
        /** @enum {integer} */
        DataContractSeverity: DataContractSeverity;
        DataQualityEvaluationData: {
            /** Format: int32 */
            id?: number;
            /** Format: int32 */
            dataContractId?: number;
            /** Format: double */
            overallScore?: number;
            /** Format: int32 */
            passedRules?: number;
            /** Format: int32 */
            failedRules?: number;
            /** Format: int32 */
            totalRules?: number;
            /** Format: int32 */
            awaitingApprovalRules?: number;
            isPartial?: boolean;
            /** Format: int32 */
            heldAlertRecipients?: number;
            /** Format: double */
            executionTimeMs?: number;
            /** Format: date-time */
            createdTime?: string;
            ruleResults?: components["schemas"]["DataQualityRuleResultData"][];
        };
        DataQualityOverviewData: {
            /** Format: int32 */
            dataSourceId?: number;
            dataSourceName?: string;
            /** Format: double */
            averageScore?: number;
            /** Format: int32 */
            totalTables?: number;
            /** Format: int32 */
            healthyTables?: number;
            /** Format: int32 */
            degradingTables?: number;
            /** Format: int32 */
            activeContracts?: number;
            /** Format: int32 */
            ownerNotAuthorizedContracts?: number;
            tableScores?: components["schemas"]["DataQualityScoreData"][];
        };
        DataQualityRuleResultData: {
            /** Format: int32 */
            id?: number;
            /** Format: int32 */
            dataContractRuleId?: number;
            ruleName?: string;
            passed?: boolean;
            /** Format: double */
            score?: number;
            actualValue?: null | string;
            expectedValue?: null | string;
            message?: null | string;
            /** Format: double */
            executionTimeMs?: number;
        };
        DataQualityScoreData: {
            /** Format: int32 */
            id?: number;
            /** Format: int32 */
            dataSourceId?: number;
            schemaName?: string;
            tableName?: string;
            /** Format: double */
            score?: number;
            /** Format: date-time */
            evaluatedAt?: string;
            trendDirection?: components["schemas"]["DataQualityTrendDirection"];
            /** Format: double */
            previousScore?: null | number;
        };
        /** @enum {integer} */
        DataQualityTrendDirection: DataQualityTrendDirection;
        DataSourceApproval: {
            /** Format: int32 */
            requestId?: number;
            kind?: components["schemas"]["ChangeApprovalKind"];
            /** Format: date-time */
            requestedTime?: string;
            awaitsFirstApproval?: boolean;
        };
        DataSourceConnectionView: {
            name?: string;
            dataSourceType?: components["schemas"]["DataSourceType"];
            databaseEngineType?: null | components["schemas"]["DatabaseEngineType"];
            host?: null | string;
            /** Format: int32 */
            port?: null | number;
            database?: null | string;
            login?: null | string;
            changedSettings?: string[];
            secretOnlyDefinition?: boolean;
            fingerprint?: null | string;
            authenticatesServer?: boolean;
            databaseReadOnlyEnforced?: boolean;
            isTargetChange?: boolean;
        };
        DataSourceEditSettings: {
            hostManaged?: boolean;
            /** Format: int32 */
            metadataMaxTables?: number;
            /** Format: int32 */
            metadataMaxColumnsPerTable?: number;
            metadataLoadTableNamesOnly?: boolean;
            metadataExcludeSchemas?: null | string;
            metadataIncludeSchemas?: null | string;
        };
        DataSourceEntry: {
            /** Format: int32 */
            id?: number;
            name?: string;
            dataSourceType?: string;
            databaseEngineType?: null | string;
            /** Format: int32 */
            queryCount?: number;
            /** Format: int32 */
            migrationJobsCount?: number;
            metadataLoadingEnabled?: boolean;
            openWhenUnlinked?: boolean;
            allowMigrationWrites?: boolean;
            /** Format: date-time */
            disabledTime?: null | string;
            disabled?: boolean;
            projects?: components["schemas"]["DataSourceProjectChip"][];
            /** Format: int32 */
            otherProjectCount?: number;
            databaseReadOnlyEnforced?: null | boolean;
            transportVerified?: null | boolean;
            editSettings?: null | components["schemas"]["DataSourceEditSettings"];
            approval?: null | components["schemas"]["DataSourceApproval"];
            awaitsFirstApproval?: boolean;
        };
        DataSourceProjectChip: {
            /** Format: int32 */
            id?: number;
            name?: string;
        };
        /** @enum {integer} */
        DataSourceType: DataSourceType;
        DeleteMigrationJobResult: {
            success: boolean;
            errorMessage: null | string;
        };
        DescribeTableColumnsBody: {
            schemaName: string;
            tableName: string;
            /** Format: int32 */
            projectId: number;
        };
        DescribeTableColumnsResult: {
            /** Format: int32 */
            columnsAsked: number;
            /** Format: int32 */
            proposalsCreated: number;
        };
        DescriptionItem: {
            /** Format: int32 */
            id?: number;
            schemaName: string;
            tableName: string;
            columnName: string;
            source?: components["schemas"]["McpDescriptionSource"];
            /** Format: date-time */
            writtenAt?: string;
            writtenBy?: null | string;
            generatedByModel?: null | string;
            /** Format: int32 */
            sourcePatchId?: null | number;
            /** Format: date-time */
            staleSince?: null | string;
            isStale?: boolean;
        };
        DocumentationPatchEntry: {
            /** Format: int32 */
            id?: number;
            /** Format: int32 */
            projectId?: number;
            /** Format: int32 */
            dataSourceId?: number;
            targetType?: components["schemas"]["McpDocPatchTarget"];
            targetIdentifier?: string;
            currentContent?: null | string;
            proposedContent?: string;
            reasoning?: string;
            /** Format: int32 */
            supportingSignalCount?: number;
            status?: components["schemas"]["McpDocPatchStatus"];
            /** Format: date-time */
            createdTime?: string;
            /** Format: date-time */
            appliedAt?: null | string;
            appliedByName?: null | string;
            canCurate?: boolean;
        };
        /**
         * @default 0
         * @enum {integer}
         */
        DocumentAudience: DocumentAudience;
        /** @enum {integer} */
        DocumentIndexingState: DocumentIndexingState;
        DocumentUploadForm: {
            file: components["schemas"]["IFormFile"];
            replace?: null | boolean;
            expectedAudience?: null | components["schemas"]["DocumentAudience"];
        };
        EmbedGrantListItem: {
            /** Format: int32 */
            id?: number;
            publicId?: string;
            name?: string;
            /** Format: int32 */
            projectId?: number;
            projectName?: null | string;
            /** Format: int32 */
            queryId?: number;
            queryName?: null | string;
            /** Format: int32 */
            queryVersionId?: number;
            /** Format: int32 */
            versionNumber?: number;
            allowedOrigins?: string[];
            lockedParameters?: string[];
            createdByLabel?: null | string;
            /** Format: date-time */
            createdTime?: string;
            /** Format: date-time */
            expiresTime?: string;
            /** Format: date-time */
            revokedTime?: null | string;
            /** Format: date-time */
            lastTokenIssuedTime?: null | string;
            status?: string;
        };
        EvalResultItem: {
            /** Format: int32 */
            id?: number;
            /** Format: int32 */
            evalRunId?: number;
            /** Format: int32 */
            evalCaseId?: number;
            generatedSql?: null | string;
            passed?: boolean;
            failureTag?: components["schemas"]["McpEvalFailureTag"];
            executionError?: null | string;
            judgeUsed?: boolean;
            judgeVerdict?: null | string;
            /** Format: int32 */
            resultRowCount?: null | number;
            /** Format: int32 */
            executionTimeMs?: number;
        };
        EvalRunListItem: {
            /** Format: int32 */
            id?: number;
            /** Format: int32 */
            projectId?: null | number;
            /** Format: int32 */
            triggeredByUserId?: null | number;
            /** Format: int32 */
            totalCases?: number;
            /** Format: int32 */
            passedCases?: number;
            /** Format: double */
            executionAccuracy?: number;
            status?: string;
            judgeEnabled?: boolean;
            trigger?: components["schemas"]["McpEvalRunTrigger"];
            /** Format: date-time */
            createdTime?: string;
        };
        ExecuteAiActorThinkCycleResult: {
            success?: boolean;
            /** Format: int32 */
            executionId?: number;
            phase?: components["schemas"]["AiActorExecutionPhase"];
            decisionSummary?: null | string;
            findings?: string[];
            /** Format: int32 */
            queriesAnalyzed?: number;
            /** Format: int32 */
            queriesCreated?: number;
            /** Format: int32 */
            queriesRefined?: number;
            /** Format: int32 */
            subscriptionsCreated?: number;
            /** Format: int32 */
            notificationsTriggered?: number;
            /** Format: int32 */
            tokensUsed?: number;
            /** Format: double */
            estimatedCost?: number;
            duration?: string;
            errorMessage?: null | string;
            actions?: components["schemas"]["ExecutedActionInfo"][];
        };
        ExecutedActionInfo: {
            actionType?: components["schemas"]["AiActorActionType"];
            reasoning?: null | string;
            success?: boolean;
            errorMessage?: null | string;
            /** Format: int32 */
            resultEntityId?: null | number;
        };
        ExecuteQueryPreviewRequest: {
            draft: null | components["schemas"]["QueryDraft"];
        };
        ExecuteStepPreviewRequest: {
            parameters: null | components["schemas"]["ParameterValue"][];
            draft: null | components["schemas"]["QueryDraft"];
        };
        ExecutionLogEntry: {
            /** Format: int32 */
            id?: number;
            /** Format: date-time */
            createdTime?: string;
            /** Format: date-time */
            completedTime?: null | string;
            status?: null | components["schemas"]["QueryExecutionLogStatus"];
            success?: boolean;
            executionContext?: null | string;
            /** Format: int32 */
            dataSourceId?: null | number;
            dataSourceName?: null | string;
            /** Format: int32 */
            triggeredByUserId?: null | number;
            /** Format: int32 */
            resultCount?: number;
            /** Format: double */
            executionTimeMs?: number;
            queryText?: string;
            errorMessage?: null | string;
        };
        ExecutionTimeDataPoint: {
            /** Format: date-time */
            date?: string;
            /** Format: double */
            avgExecutionTimeMs?: number;
            /** Format: double */
            minExecutionTimeMs?: number;
            /** Format: double */
            maxExecutionTimeMs?: number;
        };
        ExternalLoginResponse: {
            loginUrl: string;
            returnUrlParameter: string;
            logoutUrl?: null | string;
        };
        /** @enum {integer} */
        FileType: FileType;
        GenerateProjectDocumentationResult: {
            jobId: string;
        };
        GetAdminSettingsResult: {
            settings: components["schemas"]["AdminSettingsView"];
            history: components["schemas"]["AdminSettingHistoryEntry"][];
        };
        GetAiActorDetailsResult: {
            /** Format: int32 */
            actorId?: number;
            name?: string;
            instructions?: string;
            additionalContext?: null | string;
            /** Format: int32 */
            dataSourceId?: number;
            dataSourceName?: string;
            status?: components["schemas"]["AiActorStatus"];
            /** Format: int32 */
            maxQueries?: number;
            /** Format: int32 */
            maxSubscriptionsPerQuery?: number;
            requiresApproval?: boolean;
            hasOwner?: boolean;
            ownerDisplayName?: null | string;
            /** Format: int32 */
            totalTokensUsed?: number;
            /** Format: double */
            totalCost?: number;
            /** Format: date-time */
            lastThinkTime?: null | string;
            /** Format: int32 */
            thinkCount?: number;
            lastError?: null | string;
            /** Format: date-time */
            createdTime?: string;
            /** Format: date-time */
            archivedTime?: null | string;
            /** Format: int32 */
            pendingPlanCount?: number;
            queries?: components["schemas"]["AiActorQueryInfo"][];
            subscriptions?: components["schemas"]["AiActorSubscriptionInfo"][];
            recentExecutions?: components["schemas"]["AiActorExecutionInfo"][];
        };
        GetAiActorPlanResult: {
            /** Format: int32 */
            planId?: number;
            /** Format: int32 */
            actorId?: number;
            actorName?: string;
            status?: components["schemas"]["AiActorPlanStatus"];
            userInstruction?: null | string;
            analysis?: string;
            findings?: string[];
            proposedActions?: components["schemas"]["ProposedAction"][];
            /** Format: date-time */
            proposedAt?: string;
            /** Format: date-time */
            expiresAt?: string;
            isExpired?: boolean;
            /** Format: date-time */
            reviewedAt?: null | string;
            reviewedByUserId?: null | string;
            reviewerComment?: null | string;
            /** Format: date-time */
            executedAt?: null | string;
            /** Format: int32 */
            executionId?: null | number;
            /** Format: int32 */
            tokensUsed?: number;
            /** Format: double */
            estimatedCost?: number;
            model?: null | string;
            /** Format: int32 */
            version?: number;
            /** Format: int32 */
            parentPlanId?: null | number;
            mayApprove?: boolean;
            approveBlockedReason?: null | string;
            mayRejectOrRevise?: boolean;
        };
        GetControlTowerStatisticsResult: {
            statistics: components["schemas"]["ControlTowerStatistics"];
        };
        GetControlTowerSubscriptionDetailResult: {
            detail: components["schemas"]["ControlTowerSubscriptionDetail"];
        };
        GetEvaluationHistoryResult: {
            evaluations: components["schemas"]["DataQualityEvaluationData"][];
        };
        GetExecutionUptimeResult: {
            ticks: string[];
        };
        GetHomeActivityResult: {
            items: components["schemas"]["HomeActivityItem"][];
        };
        GetHomeMigrationSummaryResult: {
            /** Format: int32 */
            total: number;
            /** Format: int32 */
            successful: number;
            /** Format: int32 */
            executions: number;
            /** Format: int32 */
            errored: number;
        };
        GetHomeTaskSummaryResult: {
            /** Format: int32 */
            total: number;
            /** Format: int32 */
            open: number;
            /** Format: int32 */
            resolved: number;
        };
        GetHomeTrendsResult: {
            /** Format: int32 */
            totalSubscriptions: number;
            /** Format: int32 */
            subscriptionDelta: number;
            /** Format: int32 */
            queryExecutions30d: number;
            /** Format: double */
            queryExecutionsDelta: number;
            /** Format: int32 */
            notificationsSent30d: number;
            /** Format: int32 */
            notificationsDelta: number;
            /** Format: int32 */
            anomaliesOpen: number;
            /** Format: int32 */
            anomaliesAcknowledged: number;
            /** Format: int32 */
            anomaliesDelta: number;
            /** Format: double */
            avgExecutionMs: number;
            /** Format: double */
            avgExecutionDeltaPct: number;
            fastestQueryName: null | string;
            /** Format: double */
            fastestQueryMs: number;
            /** Format: double */
            fastestQueryDeltaMs: number;
            slowestQueryName: null | string;
            /** Format: double */
            slowestQueryMs: number;
            /** Format: double */
            slowestQueryDeltaMs: number;
            /** Format: int32 */
            dataSourcesOnline: number;
            /** Format: int32 */
            recipientsCount: number;
            /** Format: int32 */
            integrationsCount: number;
            subscriptionsSpark: number[];
            queriesSpark: number[];
            notificationsSpark: number[];
            anomaliesSpark: number[];
            queryTrend30d: number[];
            notificationsTrend30d: number[];
            perfBuckets: components["schemas"]["HomePerfBucket"][];
        };
        GetHostToolsResult: {
            enabled: boolean;
            inventory: null | components["schemas"]["HostEndpointToolInventory"];
        };
        GetImportedDocumentResult: {
            document: null | components["schemas"]["ImportedDocumentContent"];
        };
        GetImportedDocumentsResult: {
            documents: components["schemas"]["ImportedDocumentSummary"][];
        };
        GetLlmProvidersResult: {
            aiEnabled: boolean;
            providers: components["schemas"]["LlmProviderInfo"][];
        };
        GetMcpAuditLogsResult: {
            items: components["schemas"]["McpAuditLogItem"][];
            /** Format: int32 */
            totalCount: number;
            /** Format: int32 */
            page: number;
            /** Format: int32 */
            pageSize: number;
        };
        GetMcpCallerConfigurationResult: {
            inEffect?: boolean;
            bearerEnabled?: boolean;
            issuers?: string[];
            audiences?: string[];
            allowedTenants?: string[];
            oidc?: null | components["schemas"]["McpOidcCallerConfiguration"];
            users?: components["schemas"]["McpUserCallerConfiguration"];
            systems?: components["schemas"]["McpSystemCallerConfiguration"][];
        };
        GetMcpCallerGrantsResult: {
            canEdit?: boolean;
            manageMembership?: string;
            /** Format: int32 */
            unreadableEntries?: number;
            /** Format: int32 */
            version?: number;
            configured?: components["schemas"]["McpCallerGrantSet"];
            stored?: components["schemas"]["McpCallerGrantSet"];
        };
        GetMcpDeploymentLocksResult: {
            lockedFields: string[];
            locks?: components["schemas"]["McpDeploymentLock"][];
        };
        GetMcpProjectSettingsResult: {
            /** Format: int32 */
            projectId: number;
            overrides: components["schemas"]["McpProjectSettingsData"];
            effective: components["schemas"]["McpSettingsData"];
            lockedFields: string[];
            clampedFields: string[];
        };
        GetMcpSettingsResult: {
            stored?: components["schemas"]["McpSettingsData"];
            lockedFields?: string[];
            clampedFields?: string[];
            askSystemPrompt?: null | string;
            globalInstruction?: null | string;
            getContextDescription?: null | string;
            queryDescription?: null | string;
            getDocumentationDescription?: null | string;
            askDescription?: null | string;
            searchDescription?: null | string;
            /** Format: int32 */
            maxRowLimit?: number;
            enforceReadOnly?: boolean;
            enablePiiDetection?: boolean;
            customPiiPatterns?: string[];
            enableSampleValueCollection?: boolean;
            enableLearning?: boolean;
            /** Format: double */
            learningAutoApproveThreshold?: number;
            /** Format: int32 */
            learningInjectionBudgetChars?: number;
            /** Format: int32 */
            learningSignalRetentionDays?: number;
            enableSelfConsistency?: boolean;
            /** Format: int32 */
            selfConsistencyCandidateCount?: number;
            enableEvalJudge?: boolean;
            enableSemanticRetrieval?: boolean;
            /** Format: int32 */
            exemplarTopK?: number;
            enableReplayVerification?: boolean;
            /** Format: int32 */
            learningReplayMinFlips?: number;
            enableContextualRetrieval?: boolean;
            /** Format: int32 */
            docChunkWindowSentences?: number;
            /** Format: int32 */
            docChunkOverlapSentences?: number;
            /** Format: int32 */
            glossaryTopK?: number;
            /** Format: int32 */
            docChunkTopK?: number;
            enableGoldenExemplars?: boolean;
            /** Format: int32 */
            goldenExemplarTopK?: number;
            /** Format: int32 */
            goldenExemplarBudgetChars?: number;
            enableValueGrounding?: boolean;
            /** Format: int32 */
            valueGroundingMaxProbes?: number;
            enableSemanticLint?: boolean;
            /** Format: int32 */
            selfConsistencyMinTables?: number;
            retainQueryContent?: boolean;
            /** Format: int32 */
            statementTimeoutSeconds?: number;
            /** Format: int32 */
            maxResultBytes?: number;
            /** Format: double */
            maxExplainCost?: null | number;
            /** Format: int32 */
            maxConcurrentQueriesPerKey?: number;
            allowExplicitFeedbackContent?: boolean;
            enableKnowledgeItemBoost?: boolean;
            enableScheduledEval?: boolean;
            enableDocChunksInAsk?: boolean;
        };
        GetMcpToolsResult: {
            toolNames: string[];
        };
        GetNotificationDetailResult: {
            entry: null | components["schemas"]["NotificationDetailEntry"];
        };
        GetPendingPlanCountResult: {
            /** Format: int32 */
            count?: number;
        };
        GetPendingPlansResult: {
            plans?: components["schemas"]["PendingPlanSummary"][];
        };
        GetProjectDetailResult: {
            project: null | components["schemas"]["ProjectDetailEntry"];
        };
        GetProjectDocumentationResult: {
            latest: null | components["schemas"]["ProjectDocumentationDetailEntry"];
            history: components["schemas"]["ProjectDocumentationHistoryEntry"][];
            canCurate?: boolean;
        };
        GetProjectMcpContextResult: {
            context: string;
        };
        GetQueryFoldersResult: {
            folders?: components["schemas"]["QueryFolderData"][];
            /** Format: int32 */
            rootLevelQueryCount?: number;
            /** Format: int32 */
            totalQueryCount?: number;
        };
        GetRolesResult: {
            entries: components["schemas"]["RoleEntry"][];
        };
        GetSchemaHealthResult: {
            /** Format: int32 */
            tableCount?: number;
            /** Format: int32 */
            relationshipCount?: number;
            /** Format: int32 */
            verifiedRelationshipCount?: number;
            /** Format: int32 */
            unverifiedRelationshipCount?: number;
            /** Format: int32 */
            componentCount?: number;
            /** Format: int32 */
            largestComponentSize?: number;
            isolatedTables?: string[];
            junctionTables?: string[];
        };
        GetSubscriptionAnomalyChartResult: {
            hasAnomalyDetection: boolean;
            points: components["schemas"]["AnomalyChartPointDto"][];
            /** Format: double */
            baselineMean: null | number;
            /** Format: double */
            upperThreshold: null | number;
            /** Format: double */
            lowerThreshold: null | number;
        };
        GetSubscriptionDetailResult: {
            detail: components["schemas"]["SubscriptionDetail"];
        };
        GetUserSettingsResult: {
            user: components["schemas"]["UserSettingsView"];
        };
        GlossaryTermItem: {
            /** Format: int32 */
            id?: number;
            /** Format: int32 */
            projectId?: number;
            /** Format: int32 */
            dataSourceId?: null | number;
            term?: string;
            synonyms?: null | string;
            definition?: string;
            targetSchema?: null | string;
            targetTable?: null | string;
            targetColumn?: null | string;
            metricExpression?: null | string;
            isActive?: boolean;
            /** Format: date-time */
            createdTime?: string;
        };
        GoldenCandidateItem: {
            /** Format: int32 */
            signalId?: number;
            /** Format: int32 */
            projectId?: number;
            /** Format: int32 */
            dataSourceId?: number;
            question?: string;
            sql?: string;
            sqlHash?: null | string;
            isUserCorrected?: boolean;
            feedbackNote?: null | string;
            /** Format: int32 */
            askedByUserId?: null | number;
            askedByName?: null | string;
            /** Format: int32 */
            ratedByUserId?: null | number;
            ratedByName?: null | string;
            /** Format: date-time */
            createdTime?: string;
        };
        GoldenCaseItem: {
            /** Format: int32 */
            id?: number;
            /** Format: int32 */
            projectId?: number;
            /** Format: int32 */
            dataSourceId?: number;
            question?: string;
            goldSql?: string;
            /** Format: int32 */
            sourceSignalId?: null | number;
            isActive?: boolean;
            notes?: null | string;
            /** Format: date-time */
            createdTime?: string;
            /** Format: int32 */
            promotedByUserId?: null | number;
            promotedByName?: null | string;
            /** Format: int32 */
            modifiedByUserId?: null | number;
            modifiedByName?: null | string;
            goldSqlWithheld?: boolean;
            questionWithheld?: boolean;
        };
        GroundingRecheckItem: {
            kind?: components["schemas"]["GroundingRecheckKind"];
            /** Format: int32 */
            id?: number;
            /** Format: int32 */
            dataSourceId?: number;
            question?: null | string;
            sql?: null | string;
            questionRefusal?: null | string;
            sqlRefusal?: null | string;
            /** Format: int32 */
            promotedByUserId?: null | number;
            patternStatus?: null | components["schemas"]["McpPatternStatus"];
            contentHash?: null | string;
        };
        /** @enum {integer} */
        GroundingRecheckKind: GroundingRecheckKind;
        /** @enum {integer} */
        HealthStatus: HealthStatus;
        HomeActivityItem: {
            tone: string;
            icon: string;
            title: string;
            meta: null | string;
            /** Format: date-time */
            timestamp: string;
        };
        HomePerfBucket: {
            label: string;
            /** Format: double */
            avgMs: number;
            /** Format: double */
            p50Ms: number;
            /** Format: double */
            p95Ms: number;
            /** Format: double */
            p99Ms: number;
        };
        HostEndpointToolArgument: {
            name: string;
            source: string;
            required: boolean;
            description: null | string;
            type: null | string;
            properties: string[];
        };
        HostEndpointToolDetail: {
            name: string;
            toolName: string;
            description: string;
            httpMethod: string;
            route: string;
            readOnly: boolean;
            destructive: boolean;
            idempotent: boolean;
            arguments: components["schemas"]["HostEndpointToolArgument"][];
            boundFromCaller: string[];
        };
        HostEndpointToolInventory: {
            projectName: string;
            catalogMode: boolean;
            /** Format: int32 */
            namedToolLimit: number;
            writeToolsAllowed: boolean;
            tools: components["schemas"]["HostEndpointToolDetail"][];
            notExposed: string[];
        };
        /** Format: binary */
        IFormFile: string;
        ImportedDocumentContent: {
            /** Format: int32 */
            id: number;
            sourceKey: string;
            path: string;
            title: string;
            content: string;
            frontmatterJson: null | string;
            /** Format: date-time */
            importedTime: string;
            /** Format: int32 */
            knowledgeSourceId?: null | number;
            sourceUrl?: null | string;
            sourceVersion?: null | string;
            /** Format: date-time */
            sourceModifiedTime?: null | string;
            indexing?: null | components["schemas"]["DocumentIndexingState"];
        };
        ImportedDocumentSummary: {
            /** Format: int32 */
            id: number;
            sourceKey: string;
            path: string;
            title: string;
            /** Format: date-time */
            importedTime: string;
            /** Format: int32 */
            knowledgeSourceId?: null | number;
            sourceUrl?: null | string;
            sourceVersion?: null | string;
            /** Format: date-time */
            sourceModifiedTime?: null | string;
            indexing?: null | components["schemas"]["DocumentIndexingState"];
        };
        IndexMetadataDto: {
            indexName: string;
            isUnique: boolean;
            isPrimaryKey: boolean;
            columns: string[];
        };
        InstructDocumentationRequest: {
            instruction: string;
        };
        InstructDocumentationResult: {
            updatedContent: string;
        };
        IssueEmbedTokenBody: {
            parameters: null | {
                [key: string]: string;
            };
            /** Format: int32 */
            ttlSeconds: null | number;
        };
        KnowledgeGapBody: {
            question: string;
        };
        KnowledgeSourceBody: {
            name: string;
            baseUrl: string;
            spaceKeys: string[];
            labelFilter?: null | string[];
            rootPageId?: null | string;
            email?: null | string;
            apiToken?: null | string;
        };
        KnowledgeSourceItem: {
            /** Format: int32 */
            id: number;
            type: components["schemas"]["KnowledgeSourceType"];
            name: string;
            baseUrl?: null | string;
            websiteMode?: null | components["schemas"]["WebsiteReadMode"];
            spaceKeys: string[];
            labelFilter: string[];
            rootPageId?: null | string;
            pushKey?: null | string;
            apiKeyIds: number[];
            /** Format: date-time */
            lastSyncedTime?: null | string;
            /** Format: date-time */
            lastFullPassTime?: null | string;
            /** Format: date-time */
            disabledTime?: null | string;
            audience: components["schemas"]["DocumentAudience"];
            /** Format: date-time */
            createdTime: string;
            /** Format: int32 */
            documentCount: number;
            /** Format: int32 */
            lastSyncTaskId?: null | number;
            lastSyncState?: null | components["schemas"]["BackgroundTaskState"];
            /** Format: date-time */
            lastSyncRequestedTime?: null | string;
            /** Format: date-time */
            lastSyncStartedTime?: null | string;
            /** Format: date-time */
            lastSyncFinishedTime?: null | string;
            lastSyncFailureCode?: null | string;
            /** Format: int32 */
            lastSyncWarningCount?: null | number;
        };
        /** @enum {integer} */
        KnowledgeSourceType: KnowledgeSourceType;
        KnowledgeSuggestionBody: {
            question: string;
            answer?: null | string;
            link?: null | string;
        };
        KnowledgeSuggestionItem: {
            /** Format: int32 */
            id?: number;
            kind?: components["schemas"]["KnowledgeSuggestionKind"];
            question?: string;
            answer?: null | string;
            link?: null | string;
            /** Format: int32 */
            reportCount?: number;
            /** Format: date-time */
            createdTime?: string;
            /** Format: date-time */
            lastReportedTime?: string;
        };
        /** @enum {integer} */
        KnowledgeSuggestionKind: KnowledgeSuggestionKind;
        LearnedPatternEntry: {
            /** Format: int32 */
            id?: number;
            /** Format: int32 */
            projectId?: number;
            /** Format: int32 */
            dataSourceId?: number;
            schemaName?: string;
            tableName?: string;
            columnName?: null | string;
            patternType?: components["schemas"]["McpPatternType"];
            patternContent?: string;
            exampleQuestion?: null | string;
            exampleSql?: null | string;
            /** Format: int32 */
            signalCount?: number;
            /** Format: double */
            confidence?: number;
            status?: components["schemas"]["McpPatternStatus"];
            /** Format: date-time */
            createdTime?: string;
            /** Format: date-time */
            lastRefreshedAt?: null | string;
            reviewedByName?: null | string;
            /** Format: date-time */
            reviewedAt?: null | string;
            lastReplayPassed?: null | boolean;
            canCurate?: boolean;
            exampleSqlWithheld?: boolean;
            exampleQuestionWithheld?: boolean;
            contentHash?: null | string;
        };
        LearningStatsResult: {
            /** Format: int32 */
            totalSignals?: number;
            /** Format: int32 */
            signals7d?: number;
            /** Format: int32 */
            signals30d?: number;
            /** Format: double */
            successRate?: number;
            /** Format: int32 */
            patternsApproved?: number;
            /** Format: int32 */
            patternsPending?: number;
            /** Format: int32 */
            patternsRejected?: number;
            /** Format: int32 */
            patchesApplied?: number;
            /** Format: int32 */
            patchesProposed?: number;
            problemTables?: components["schemas"]["ProblemTableEntry"][];
        };
        LinkProjectDataSourcesRequest: {
            dataSourceIds: number[];
        };
        LinkProjectDataSourcesResult: {
            /** Format: int32 */
            projectId: number;
            linkedDataSourceIds: number[];
        };
        LlmConnectionView: {
            fromHostConfiguration?: boolean;
            provider?: null | components["schemas"]["AiProvider"];
            endpoint?: null | string;
            endpointFingerprint?: null | string;
            region?: null | string;
            bedrockAuthMode?: components["schemas"]["BedrockAuthMode"];
            model?: null | string;
            fastModel?: null | string;
            basedOn?: null | string;
            credentials?: components["schemas"]["LlmCredentialView"][];
        };
        LlmCredentialView: {
            name?: string;
            fingerprint?: string;
        };
        LlmProviderInfo: {
            provider: components["schemas"]["AiProvider"];
            requiresApiKey: boolean;
        };
        LoginRequest: {
            username: null | string;
            password: null | string;
            /** @default false */
            rememberMe?: boolean;
            newPassword?: null | string;
        };
        LoginResponse: {
            success?: boolean;
            error?: null | string;
            redirectUrl?: null | string;
            passwordChangeRequired?: boolean;
        };
        McpAccessMappingConfiguration: {
            key: string;
            globalRole: null | string;
            projects: components["schemas"]["McpAccessMappingProject"][];
        };
        McpAccessMappingProject: {
            projectId: string;
            role: string;
        };
        McpAuditLogItem: {
            /** Format: int32 */
            id: number;
            /** Format: date-time */
            createdTime: string;
            /** Format: int32 */
            userId: null | number;
            tool: string;
            parameters: null | string;
            /** Format: int32 */
            dataSourceId: null | number;
            /** Format: int32 */
            projectId: null | number;
            /** Format: int32 */
            executionTimeMs: number;
            /** Format: int32 */
            resultRowCount: null | number;
            errorMessage: null | string;
            callerKind: null | string;
            callerHash: null | string;
            traceId: null | string;
            spanId: null | string;
            mcpSessionId: null | string;
            upstreamRequestId: null | string;
            /** Format: int32 */
            apiKeyId: null | number;
            contentHash: null | string;
            statements: components["schemas"]["McpAuditStatementItem"][];
            projectName: null | string;
            userLabel: null | string;
            callerName: null | string;
            clientName: null | string;
            clientVersion: null | string;
            /** Format: int32 */
            httpStatusCode: null | number;
            /** Format: int32 */
            responseBytes: null | number;
        };
        McpAuditStatementItem: {
            /** Format: int32 */
            id: number;
            purpose: string;
            /** Format: int32 */
            dataSourceId: null | number;
            /** Format: int32 */
            rowCount: null | number;
            /** Format: int32 */
            durationMs: null | number;
            errorClass: null | string;
            sqlHash: null | string;
            sql: null | string;
        };
        McpCallerGrantSet: {
            groupProjects: components["schemas"]["McpGroupProjectsConfiguration"][];
            accessMappings: components["schemas"]["McpAccessMappingConfiguration"][];
        };
        McpDeploymentLock: {
            fieldName: string;
            lockName: string;
        };
        /** @enum {integer} */
        McpDescriptionSource: McpDescriptionSource;
        /** @enum {integer} */
        McpDocPatchStatus: McpDocPatchStatus;
        /** @enum {integer} */
        McpDocPatchTarget: McpDocPatchTarget;
        /** @enum {integer} */
        McpEvalFailureTag: McpEvalFailureTag;
        /** @enum {integer} */
        McpEvalRunTrigger: McpEvalRunTrigger;
        /** @enum {integer} */
        McpFeedbackReason: McpFeedbackReason;
        McpGroupProjectsConfiguration: {
            key: string;
            projectIds: number[];
        };
        McpHostClaimMappingConfiguration: {
            key: string;
            claimTypes: string[];
        };
        McpOidcCallerConfiguration: {
            authority?: string;
            requiredScopes?: string[];
            allowedClientIds?: string[];
            allowAnyClient?: boolean;
            subjectClaim?: string;
            rolesClaim?: null | string;
            groupsClaim?: null | string;
        };
        McpOverviewBuiltInTool: {
            name: string;
            title: string;
        };
        McpOverviewResult: {
            builtInTools: components["schemas"]["McpOverviewBuiltInTool"][];
            /** Format: int32 */
            savedQueryNamedToolLimit: number;
        };
        McpOverviewSavedQuery: {
            /** Format: int32 */
            queryId?: number;
            name?: string;
            toolName?: string;
            description?: null | string;
            hasRunnableVersion?: boolean;
        };
        /** @enum {integer} */
        McpPatternStatus: McpPatternStatus;
        /** @enum {integer} */
        McpPatternType: McpPatternType;
        McpProjectSettingsData: {
            globalInstruction?: null | string;
            /** Format: int32 */
            maxRowLimit?: null | number;
            enforceReadOnly?: null | boolean;
            enablePiiDetection?: null | boolean;
            customPiiPatterns?: null | string[];
            enableSampleValueCollection?: null | boolean;
            enableLearning?: null | boolean;
            /** Format: double */
            learningAutoApproveThreshold?: null | number;
            /** Format: int32 */
            learningInjectionBudgetChars?: null | number;
            /** Format: int32 */
            learningSignalRetentionDays?: null | number;
            enableSelfConsistency?: null | boolean;
            /** Format: int32 */
            selfConsistencyCandidateCount?: null | number;
            enableEvalJudge?: null | boolean;
            enableSemanticRetrieval?: null | boolean;
            /** Format: int32 */
            exemplarTopK?: null | number;
            enableReplayVerification?: null | boolean;
            /** Format: int32 */
            learningReplayMinFlips?: null | number;
            enableContextualRetrieval?: null | boolean;
            /** Format: int32 */
            docChunkWindowSentences?: null | number;
            /** Format: int32 */
            docChunkOverlapSentences?: null | number;
            /** Format: int32 */
            glossaryTopK?: null | number;
            /** Format: int32 */
            docChunkTopK?: null | number;
            enableGoldenExemplars?: null | boolean;
            /** Format: int32 */
            goldenExemplarTopK?: null | number;
            /** Format: int32 */
            goldenExemplarBudgetChars?: null | number;
            enableValueGrounding?: null | boolean;
            /** Format: int32 */
            valueGroundingMaxProbes?: null | number;
            enableSemanticLint?: null | boolean;
            /** Format: int32 */
            selfConsistencyMinTables?: null | number;
            retainQueryContent?: null | boolean;
            /** Format: int32 */
            statementTimeoutSeconds?: null | number;
            /** Format: int32 */
            maxResultBytes?: null | number;
            /** Format: double */
            maxExplainCost?: null | number;
            /** Format: int32 */
            maxConcurrentQueriesPerKey?: null | number;
            allowExplicitFeedbackContent?: null | boolean;
            enableKnowledgeItemBoost?: null | boolean;
            enableScheduledEval?: null | boolean;
            enableDocChunksInAsk?: null | boolean;
        };
        McpSettingsData: {
            askSystemPrompt?: null | string;
            globalInstruction?: null | string;
            getContextDescription?: null | string;
            queryDescription?: null | string;
            getDocumentationDescription?: null | string;
            askDescription?: null | string;
            searchDescription?: null | string;
            /** Format: int32 */
            maxRowLimit?: number;
            enforceReadOnly?: boolean;
            enablePiiDetection?: boolean;
            customPiiPatterns?: string[];
            enableSampleValueCollection?: boolean;
            enableLearning?: boolean;
            /** Format: double */
            learningAutoApproveThreshold?: number;
            /** Format: int32 */
            learningInjectionBudgetChars?: number;
            /** Format: int32 */
            learningSignalRetentionDays?: number;
            enableSelfConsistency?: boolean;
            /** Format: int32 */
            selfConsistencyCandidateCount?: number;
            enableEvalJudge?: boolean;
            enableSemanticRetrieval?: boolean;
            /** Format: int32 */
            exemplarTopK?: number;
            enableReplayVerification?: boolean;
            /** Format: int32 */
            learningReplayMinFlips?: number;
            enableContextualRetrieval?: boolean;
            /** Format: int32 */
            docChunkWindowSentences?: number;
            /** Format: int32 */
            docChunkOverlapSentences?: number;
            /** Format: int32 */
            glossaryTopK?: number;
            /** Format: int32 */
            docChunkTopK?: number;
            enableGoldenExemplars?: boolean;
            /** Format: int32 */
            goldenExemplarTopK?: number;
            /** Format: int32 */
            goldenExemplarBudgetChars?: number;
            enableValueGrounding?: boolean;
            /** Format: int32 */
            valueGroundingMaxProbes?: number;
            enableSemanticLint?: boolean;
            /** Format: int32 */
            selfConsistencyMinTables?: number;
            retainQueryContent?: boolean;
            /** Format: int32 */
            statementTimeoutSeconds?: number;
            /** Format: int32 */
            maxResultBytes?: number;
            /** Format: double */
            maxExplainCost?: null | number;
            /** Format: int32 */
            maxConcurrentQueriesPerKey?: number;
            allowExplicitFeedbackContent?: boolean;
            enableKnowledgeItemBoost?: boolean;
            enableScheduledEval?: boolean;
            enableDocChunksInAsk?: boolean;
        };
        McpSystemCallerConfiguration: {
            name?: string;
            clientId?: null | string;
            objectId?: null | string;
            projectIds?: number[];
            scope?: string;
            hostClaimTypes?: string[];
        };
        McpUserCallerConfiguration: {
            enabled?: boolean;
            requiredRoles?: string[];
            requiredGroups?: string[];
            allowAnyTenantUser?: boolean;
            projectIds?: number[];
            groupProjects?: components["schemas"]["McpGroupProjectsConfiguration"][];
            accessMappings?: components["schemas"]["McpAccessMappingConfiguration"][];
            manageMembership?: string;
            scope?: string;
            autoProvision?: boolean;
            defaultRoleName?: string;
            hostClaimMappings?: components["schemas"]["McpHostClaimMappingConfiguration"][];
        };
        /** @enum {integer} */
        McpUserVerdict: McpUserVerdict;
        MemberCandidate: {
            /** Format: int32 */
            userId: number;
            displayName: string;
            isMember: boolean;
            canAdd: boolean;
        };
        MigrationExecutionDto: {
            /** Format: int32 */
            id: number;
            /** Format: int32 */
            migrationJobId: number;
            migrationJobName: string;
            /** Format: date-time */
            startedAt: string;
            /** Format: date-time */
            completedAt: null | string;
            status: components["schemas"]["MigrationStatus"];
            /** Format: int32 */
            sourceRowsRead: number;
            /** Format: int32 */
            destinationRowsWritten: number;
            /** Format: int32 */
            rowsSkipped: number;
            /** Format: int32 */
            rowsFailed: number;
            executionDuration: string;
            /** Format: double */
            rowsPerSecond: number;
            errorMessage: null | string;
            /** Format: int32 */
            retryAttempt: number;
            isRetry: boolean;
            jobArchived?: boolean;
        };
        MigrationJobDefinitionView: {
            /** Format: int32 */
            sourceDataSourceId?: number;
            sourceDataSourceName?: null | string;
            queryText?: string;
            /** Format: int32 */
            destinationDataSourceId?: number;
            destinationDataSourceName?: null | string;
            destinationTable?: string;
            mode?: components["schemas"]["MigrationMode"];
            transformationScript?: null | string;
        };
        MigrationJobListItem: {
            /** Format: int32 */
            id?: number;
            name?: string;
            description?: string;
            /** Format: int32 */
            dataSourceId?: number;
            dataSourceName?: string;
            /** Format: int32 */
            destinationDataSourceId?: number;
            destinationDataSourceName?: string;
            destinationTable?: string;
            mode?: components["schemas"]["MigrationMode"];
            isEnabled?: boolean;
            schedule?: null | string;
            /** Format: date-time */
            createdTime?: string;
            awaitingApproval?: boolean;
            /** Format: int32 */
            pendingApprovalRequestId?: null | number;
            lastApprovalDecision?: null | components["schemas"]["ChangeApprovalOutcome"];
        };
        /** @enum {integer} */
        MigrationMode: MigrationMode;
        /** @enum {integer} */
        MigrationStatus: MigrationStatus;
        MoveQueryToFolderRequest: {
            /** Format: int32 */
            folderId: null | number;
        };
        NotificationDetailEntry: {
            /** Format: int32 */
            id: number;
            /** Format: int32 */
            queryId: number;
            queryName: string;
            /** Format: int32 */
            subscriptionId: number;
            recipientName: string;
            type: components["schemas"]["NotificationType"];
            status: components["schemas"]["NotificationStatus"];
            /** Format: date-time */
            createdTime: string;
            /** Format: date-time */
            sentAt: string;
            /** Format: double */
            executionTimeMs: number;
            /** Format: int32 */
            resultCount: null | number;
            results: null | string;
        };
        NotificationEntry: {
            /** Format: int32 */
            id: number;
            /** Format: int32 */
            subscriptionId: number;
            queryName: string;
            status: components["schemas"]["NotificationStatus"];
            /** Format: int32 */
            resultCount: number;
            /** Format: double */
            executionTimeMs: number;
            /** Format: date-time */
            createdTime: string;
            /** Format: int32 */
            aiActorId: null | number;
            aiActorName: null | string;
            comment: null | string;
            recipientNames: string[];
        };
        NotificationStatisticsEntry: {
            /** Format: date-time */
            date?: string;
            /** Format: int32 */
            totalExecutions?: number;
            /** Format: int32 */
            successfulNotifications?: number;
            /** Format: int32 */
            failedExecutions?: number;
            /** Format: double */
            successRate?: number;
        };
        /** @enum {integer} */
        NotificationStatus: NotificationStatus;
        /** @enum {integer} */
        NotificationTrigger: NotificationTrigger;
        /** @enum {integer} */
        NotificationType: NotificationType;
        OwnedResourceItem: {
            /** Format: int32 */
            id?: number;
            kind?: components["schemas"]["OwnedResourceKind"];
            name?: string;
            isOwner?: boolean;
            isCreator?: boolean;
            isLastModifier?: boolean;
            nameWithheld?: boolean;
            /** Format: date-time */
            createdTime?: string;
            /** Format: date-time */
            modifiedTime?: null | string;
        };
        /** @enum {integer} */
        OwnedResourceKind: OwnedResourceKind;
        PagedListOfAdminApiKeyEntry: {
            items: components["schemas"]["AdminApiKeyEntry"][];
            /** Format: int32 */
            totalCount: number;
            /** Format: int32 */
            pageCount: number;
        };
        PagedListOfAiActorListItem: {
            items: components["schemas"]["AiActorListItem"][];
            /** Format: int32 */
            totalCount: number;
            /** Format: int32 */
            pageCount: number;
        };
        PagedListOfApiKeyEntry: {
            items: components["schemas"]["ApiKeyEntry"][];
            /** Format: int32 */
            totalCount: number;
            /** Format: int32 */
            pageCount: number;
        };
        PagedListOfApprovalRequestSummary: {
            items: components["schemas"]["ApprovalRequestSummary"][];
            /** Format: int32 */
            totalCount: number;
            /** Format: int32 */
            pageCount: number;
        };
        PagedListOfChangeApprovalSummary: {
            items: components["schemas"]["ChangeApprovalSummary"][];
            /** Format: int32 */
            totalCount: number;
            /** Format: int32 */
            pageCount: number;
        };
        PagedListOfControlTowerSubscriptionHealthData: {
            items: components["schemas"]["ControlTowerSubscriptionHealthData"][];
            /** Format: int32 */
            totalCount: number;
            /** Format: int32 */
            pageCount: number;
        };
        PagedListOfDataContractData: {
            items: components["schemas"]["DataContractData"][];
            /** Format: int32 */
            totalCount: number;
            /** Format: int32 */
            pageCount: number;
        };
        PagedListOfDataQualityOverviewData: {
            items: components["schemas"]["DataQualityOverviewData"][];
            /** Format: int32 */
            totalCount: number;
            /** Format: int32 */
            pageCount: number;
        };
        PagedListOfDataSourceEntry: {
            items: components["schemas"]["DataSourceEntry"][];
            /** Format: int32 */
            totalCount: number;
            /** Format: int32 */
            pageCount: number;
        };
        PagedListOfDescriptionItem: {
            items: components["schemas"]["DescriptionItem"][];
            /** Format: int32 */
            totalCount: number;
            /** Format: int32 */
            pageCount: number;
        };
        PagedListOfDocumentationPatchEntry: {
            items: components["schemas"]["DocumentationPatchEntry"][];
            /** Format: int32 */
            totalCount: number;
            /** Format: int32 */
            pageCount: number;
        };
        PagedListOfEmbedGrantListItem: {
            items: components["schemas"]["EmbedGrantListItem"][];
            /** Format: int32 */
            totalCount: number;
            /** Format: int32 */
            pageCount: number;
        };
        PagedListOfEvalResultItem: {
            items: components["schemas"]["EvalResultItem"][];
            /** Format: int32 */
            totalCount: number;
            /** Format: int32 */
            pageCount: number;
        };
        PagedListOfExecutionLogEntry: {
            items: components["schemas"]["ExecutionLogEntry"][];
            /** Format: int32 */
            totalCount: number;
            /** Format: int32 */
            pageCount: number;
        };
        PagedListOfGlossaryTermItem: {
            items: components["schemas"]["GlossaryTermItem"][];
            /** Format: int32 */
            totalCount: number;
            /** Format: int32 */
            pageCount: number;
        };
        PagedListOfGoldenCandidateItem: {
            items: components["schemas"]["GoldenCandidateItem"][];
            /** Format: int32 */
            totalCount: number;
            /** Format: int32 */
            pageCount: number;
        };
        PagedListOfGoldenCaseItem: {
            items: components["schemas"]["GoldenCaseItem"][];
            /** Format: int32 */
            totalCount: number;
            /** Format: int32 */
            pageCount: number;
        };
        PagedListOfKnowledgeSourceItem: {
            items: components["schemas"]["KnowledgeSourceItem"][];
            /** Format: int32 */
            totalCount: number;
            /** Format: int32 */
            pageCount: number;
        };
        PagedListOfKnowledgeSuggestionItem: {
            items: components["schemas"]["KnowledgeSuggestionItem"][];
            /** Format: int32 */
            totalCount: number;
            /** Format: int32 */
            pageCount: number;
        };
        PagedListOfLearnedPatternEntry: {
            items: components["schemas"]["LearnedPatternEntry"][];
            /** Format: int32 */
            totalCount: number;
            /** Format: int32 */
            pageCount: number;
        };
        PagedListOfMcpOverviewSavedQuery: {
            items: components["schemas"]["McpOverviewSavedQuery"][];
            /** Format: int32 */
            totalCount: number;
            /** Format: int32 */
            pageCount: number;
        };
        PagedListOfMigrationExecutionDto: {
            items: components["schemas"]["MigrationExecutionDto"][];
            /** Format: int32 */
            totalCount: number;
            /** Format: int32 */
            pageCount: number;
        };
        PagedListOfMigrationJobListItem: {
            items: components["schemas"]["MigrationJobListItem"][];
            /** Format: int32 */
            totalCount: number;
            /** Format: int32 */
            pageCount: number;
        };
        PagedListOfNotificationEntry: {
            items: components["schemas"]["NotificationEntry"][];
            /** Format: int32 */
            totalCount: number;
            /** Format: int32 */
            pageCount: number;
        };
        PagedListOfOwnedResourceItem: {
            items: components["schemas"]["OwnedResourceItem"][];
            /** Format: int32 */
            totalCount: number;
            /** Format: int32 */
            pageCount: number;
        };
        PagedListOfProjectMemberEntry: {
            items: components["schemas"]["ProjectMemberEntry"][];
            /** Format: int32 */
            totalCount: number;
            /** Format: int32 */
            pageCount: number;
        };
        PagedListOfProjectSummaryEntry: {
            items: components["schemas"]["ProjectSummaryEntry"][];
            /** Format: int32 */
            totalCount: number;
            /** Format: int32 */
            pageCount: number;
        };
        PagedListOfQueryChangeHistoryItem: {
            items: components["schemas"]["QueryChangeHistoryItem"][];
            /** Format: int32 */
            totalCount: number;
            /** Format: int32 */
            pageCount: number;
        };
        PagedListOfQueryFeedbackItem: {
            items: components["schemas"]["QueryFeedbackItem"][];
            /** Format: int32 */
            totalCount: number;
            /** Format: int32 */
            pageCount: number;
        };
        PagedListOfQueryFolderData: {
            items: components["schemas"]["QueryFolderData"][];
            /** Format: int32 */
            totalCount: number;
            /** Format: int32 */
            pageCount: number;
        };
        PagedListOfQueryListItem: {
            items: components["schemas"]["QueryListItem"][];
            /** Format: int32 */
            totalCount: number;
            /** Format: int32 */
            pageCount: number;
        };
        PagedListOfQueryVersionSummary: {
            items: components["schemas"]["QueryVersionSummary"][];
            /** Format: int32 */
            totalCount: number;
            /** Format: int32 */
            pageCount: number;
        };
        PagedListOfQuestionAnswerItem: {
            items: components["schemas"]["QuestionAnswerItem"][];
            /** Format: int32 */
            totalCount: number;
            /** Format: int32 */
            pageCount: number;
        };
        PagedListOfRecipientEntry: {
            items: components["schemas"]["RecipientEntry"][];
            /** Format: int32 */
            totalCount: number;
            /** Format: int32 */
            pageCount: number;
        };
        PagedListOfSchemaRelationshipItem: {
            items: components["schemas"]["SchemaRelationshipItem"][];
            /** Format: int32 */
            totalCount: number;
            /** Format: int32 */
            pageCount: number;
        };
        PagedListOfSecurityAuditEventItem: {
            items: components["schemas"]["SecurityAuditEventItem"][];
            /** Format: int32 */
            totalCount: number;
            /** Format: int32 */
            pageCount: number;
        };
        PagedListOfSubscriptionEntry: {
            items: components["schemas"]["SubscriptionEntry"][];
            /** Format: int32 */
            totalCount: number;
            /** Format: int32 */
            pageCount: number;
        };
        PagedListOfTaskEntry: {
            items: components["schemas"]["TaskEntry"][];
            /** Format: int32 */
            totalCount: number;
            /** Format: int32 */
            pageCount: number;
        };
        PagedListOfUploadedDocumentItem: {
            items: components["schemas"]["UploadedDocumentItem"][];
            /** Format: int32 */
            totalCount: number;
            /** Format: int32 */
            pageCount: number;
        };
        PagedListOfUserEntry: {
            items: components["schemas"]["UserEntry"][];
            /** Format: int32 */
            totalCount: number;
            /** Format: int32 */
            pageCount: number;
        };
        /** @enum {integer} */
        ParameterType: ParameterType;
        ParameterValue: {
            name?: string;
            value?: string;
        };
        PauseAiActorResult: {
            success?: boolean;
            /** Format: int32 */
            actorId?: number;
        };
        PendingPlanSummary: {
            /** Format: int32 */
            planId?: number;
            /** Format: int32 */
            actorId?: number;
            actorName?: string;
            userInstruction?: null | string;
            analysis?: string;
            /** Format: int32 */
            actionCount?: number;
            /** Format: date-time */
            proposedAt?: string;
            /** Format: date-time */
            expiresAt?: string;
            /** Format: int32 */
            version?: number;
            /** Format: int32 */
            tokensUsed?: number;
            /** Format: double */
            estimatedCost?: number;
        };
        PreviewSchemaRelationshipDiscoveryResult: {
            proposals: components["schemas"]["ProposedRelationshipItem"][];
        };
        ProblemTableEntry: {
            tablesUsed?: string;
            /** Format: int32 */
            totalQueries?: number;
            /** Format: int32 */
            errorCount?: number;
            /** Format: double */
            errorRate?: number;
        };
        ProjectDataSourceEntry: {
            /** Format: int32 */
            id: number;
            name: string;
            type: string;
            /** Format: int32 */
            tableCount: number;
            /** Format: double */
            qualityScore: null | number;
        };
        ProjectDetailEntry: {
            /** Format: int32 */
            id: number;
            name: string;
            description: null | string;
            /** Format: int32 */
            totalTables: number;
            /** Format: double */
            qualityScore: null | number;
            /** Format: int32 */
            codeReferenceCount: number;
            /** Format: date-time */
            lastScanAt: null | string;
            dataSources: components["schemas"]["ProjectDataSourceEntry"][];
            repositories: components["schemas"]["ProjectRepositoryEntry"][];
            hasDocumentation: boolean;
            requiresMembership: boolean;
            myRole: null | components["schemas"]["ProjectRole"];
            canManageMembers: boolean;
            openlyReachableDataSourceIds: number[];
            sharedSourceProjects: components["schemas"]["SharedSourceProjectEntry"][];
            sharedSourceGuardrails: components["schemas"]["SharedSourceGuardrailsEntry"][];
            membershipManagement: components["schemas"]["ProjectMembershipManagement"];
        };
        ProjectDocSectionEntry: {
            /** Format: int32 */
            id: number;
            sectionType: components["schemas"]["ProjectDocSectionType"];
            title: string;
            content: string;
            /** Format: int32 */
            sortOrder: number;
            /** Format: date-time */
            editedTime?: null | string;
        };
        /** @enum {integer} */
        ProjectDocSectionType: ProjectDocSectionType;
        ProjectDocumentationDetailEntry: {
            /** Format: int32 */
            id: number;
            /** Format: date-time */
            generatedAt: string;
            generatedByModel: string;
            /** Format: int32 */
            dataSourcesAnalyzed: number;
            /** Format: int32 */
            tablesAnalyzed: number;
            /** Format: int32 */
            codeReferencesAnalyzed: number;
            /** Format: int32 */
            inputTokens: number;
            /** Format: int32 */
            outputTokens: number;
            /** Format: double */
            estimatedCost: number;
            generationDuration: string;
            sections: components["schemas"]["ProjectDocSectionEntry"][];
        };
        ProjectDocumentationHistoryEntry: {
            /** Format: int32 */
            id: number;
            /** Format: date-time */
            generatedAt: string;
            generatedByModel: string;
            /** Format: int32 */
            tablesAnalyzed: number;
            /** Format: int32 */
            sectionsCount: number;
            /** Format: int32 */
            totalTokens: number;
            /** Format: double */
            estimatedCost: number;
        };
        ProjectMemberEntry: {
            /** Format: int32 */
            userId: number;
            displayName: string;
            role: components["schemas"]["ProjectRole"];
            isActive: boolean;
            /** Format: date-time */
            addedAt: string;
            /** Format: date-time */
            modifiedAt: null | string;
            canChange: boolean;
            source?: components["schemas"]["ProjectMemberSource"];
            /** @default true */
            canRemove?: boolean;
            /** @default false */
            canForceRemove?: boolean;
        };
        /** @enum {integer} */
        ProjectMembershipManagement: ProjectMembershipManagement;
        /**
         * @default 0
         * @enum {integer}
         */
        ProjectMemberSource: ProjectMemberSource;
        ProjectRepositoryEntry: {
            /** Format: int32 */
            id: number;
            name: string;
            url: string;
            scanStatus: null | string;
            /** Format: date-time */
            lastScanAt: null | string;
            /** Format: int32 */
            referenceCount: number;
            hasAccessToken: boolean;
            partialScan?: boolean;
            partialScanReasons?: string[];
        };
        /** @enum {integer} */
        ProjectRole: ProjectRole;
        ProjectSummaryEntry: {
            /** Format: int32 */
            id: number;
            name: string;
            description: null | string;
            /** Format: int32 */
            dataSourceCount: number;
            /** Format: int32 */
            repositoryCount: number;
            /** Format: double */
            qualityScore: null | number;
            lastScanStatus: null | string;
            /** Format: date-time */
            lastScanAt: null | string;
            /** Format: date-time */
            createdAt: string;
            requiresMembership: boolean;
            myRole: null | components["schemas"]["ProjectRole"];
            /** Format: int32 */
            memberCount: number;
        };
        PromoteSignalToGoldenBody: {
            /** Format: int32 */
            signalId: number;
            reviewedSqlHash: string;
            notes: null | string;
        };
        PromoteSignalToGoldenResult: {
            /** Format: int32 */
            evalCaseId: number;
            alreadyPromoted?: boolean;
        };
        ProposedAction: {
            actionType?: components["schemas"]["AiActorActionType"];
            reasoning?: string;
            parameters?: Record<string, never>;
            currentSql?: null | string;
            proposedSql?: null | string;
            isLocked?: boolean;
            targetQueryName?: null | string;
            /** Format: int32 */
            targetQueryId?: null | number;
        };
        ProposedRelationshipItem: {
            sourceSchema: string;
            sourceTable: string;
            sourceColumn: string;
            targetSchema: string;
            targetTable: string;
            targetColumn: string;
            label: string;
            origin?: components["schemas"]["SchemaRelationshipOrigin"];
            cardinality?: components["schemas"]["SchemaRelationshipCardinality"];
            /** Format: double */
            confidence?: number;
        };
        PushDocumentBody: {
            title: string;
            content: string;
            link?: null | string;
        };
        PushDocumentResult: {
            /** Format: int32 */
            documentId: number;
            outcome: string;
            reindexFailed: boolean;
            indexingPending: boolean;
        };
        QueryChangeHistoryItem: {
            /** Format: int32 */
            id?: number;
            /** Format: int32 */
            queryStepId?: number;
            queryStepName?: null | string;
            /** Format: int32 */
            queryStepOrder?: number;
            /** Format: int32 */
            aiActorId?: null | number;
            aiActorName?: null | string;
            /** Format: int32 */
            aiActorExecutionId?: null | number;
            /** Format: int32 */
            aiActorPlanId?: null | number;
            userId?: null | string;
            previousSql?: string;
            newSql?: string;
            changeReason?: null | string;
            changeSource?: components["schemas"]["ChangeSource"];
            /** Format: date-time */
            changedAt?: string;
        };
        QueryData: {
            /** Format: int32 */
            queryId?: null | number;
            name?: string;
            description?: null | string;
            /** Format: int32 */
            folderId?: null | number;
            folderPath?: null | string;
            /** Format: date-time */
            createdTime?: string;
            /** Format: int32 */
            subscriptionsCount?: number;
            steps?: components["schemas"]["QueryStepData"][];
            finalQuery?: null | string;
            /** Format: int32 */
            finalQueryDataSourceId?: null | number;
            /** Format: int32 */
            baseVersionId?: null | number;
            isMultiStep?: boolean;
            isCrossDataSource?: boolean;
            isCrossDatabase?: boolean;
            dataSourceNames?: null | string[];
            databaseEngines?: null | components["schemas"]["DatabaseEngineType"][];
            /** Format: int32 */
            aiActorId?: null | number;
            aiActorName?: null | string;
            sqlValue?: string;
            /** Format: int32 */
            dataSourceId?: number;
            dataSourceName?: string;
            parameters?: components["schemas"]["QueryParameterData"][];
        };
        QueryDetailsData: {
            /** Format: int32 */
            id?: number;
            name?: string;
            description?: null | string;
            /** Format: date-time */
            createdTime?: string;
            /** Format: int32 */
            totalExecutions?: number;
            /** Format: int32 */
            sentNotifications?: number;
            steps?: components["schemas"]["QueryStepData"][];
            finalQuery?: null | string;
            /** Format: int32 */
            finalQueryDataSourceId?: null | number;
            /** Format: int32 */
            aiActorId?: null | number;
            aiActorName?: null | string;
            /** Format: int32 */
            activeVersionId?: null | number;
            isLocked?: boolean;
            mcpToolEnabled?: boolean;
            mcpToolName?: null | string;
            mcpToolDescription?: null | string;
            /** Format: int32 */
            mcpToolRunnableVersionNumber?: null | number;
            mcpToolIssue?: null | string;
            subscriptions?: components["schemas"]["SubscriptionListData"][];
            notificationHistory?: components["schemas"]["NotificationStatisticsEntry"][];
            /** Format: double */
            avgExecutionTimeMs?: number;
            /** Format: double */
            minExecutionTimeMs?: number;
            /** Format: double */
            maxExecutionTimeMs?: number;
            executionTimeHistory?: components["schemas"]["ExecutionTimeDataPoint"][];
            isMultiStep?: boolean;
            isCrossDataSource?: boolean;
            isCrossDatabase?: boolean;
            dataSourceNames?: null | string[];
            databaseEngines?: null | components["schemas"]["DatabaseEngineType"][];
            sqlValue?: null | string;
            dataSourceName?: null | string;
            parameters?: null | components["schemas"]["QueryParameterData"][];
        };
        QueryDraft: {
            steps?: components["schemas"]["QueryStepData"][];
            finalQuery?: null | string;
        };
        /** @enum {integer} */
        QueryExecutionLogStatus: QueryExecutionLogStatus;
        QueryFeedbackItem: {
            /** Format: int32 */
            signalId?: number;
            /** Format: int32 */
            projectId?: null | number;
            projectName?: null | string;
            /** Format: int32 */
            dataSourceId?: null | number;
            tool?: string;
            question?: string;
            verdict?: components["schemas"]["McpUserVerdict"];
            reason?: null | components["schemas"]["McpFeedbackReason"];
            note?: null | string;
            answerSql?: null | string;
            correctedSql?: null | string;
            fromCurator?: boolean;
            promoted?: boolean;
            /** Format: int32 */
            askedByUserId?: null | number;
            askedByName?: null | string;
            /** Format: int32 */
            ratedByUserId?: null | number;
            ratedByName?: null | string;
            /** Format: date-time */
            createdTime?: string;
        };
        QueryFolderData: {
            /** Format: int32 */
            id?: number;
            name?: string;
            description?: null | string;
            /** Format: int32 */
            parentFolderId?: null | number;
            path?: string;
            /** Format: int32 */
            sortOrder?: number;
            /** Format: int32 */
            queryCount?: number;
            /** Format: int32 */
            childFolderCount?: number;
        };
        QueryListItem: {
            recentRuns?: string[];
            /** Format: double */
            averageExecutionMs?: null | number;
            /** Format: date-time */
            lastRunTime?: null | string;
            /** Format: int32 */
            queryId?: null | number;
            name?: string;
            description?: null | string;
            /** Format: int32 */
            folderId?: null | number;
            folderPath?: null | string;
            /** Format: date-time */
            createdTime?: string;
            /** Format: int32 */
            subscriptionsCount?: number;
            steps?: components["schemas"]["QueryStepData"][];
            finalQuery?: null | string;
            /** Format: int32 */
            finalQueryDataSourceId?: null | number;
            /** Format: int32 */
            baseVersionId?: null | number;
            isMultiStep?: boolean;
            isCrossDataSource?: boolean;
            isCrossDatabase?: boolean;
            dataSourceNames?: null | string[];
            databaseEngines?: null | components["schemas"]["DatabaseEngineType"][];
            /** Format: int32 */
            aiActorId?: null | number;
            aiActorName?: null | string;
            sqlValue?: string;
            /** Format: int32 */
            dataSourceId?: number;
            dataSourceName?: string;
            parameters?: components["schemas"]["QueryParameterData"][];
        };
        QueryParameterData: {
            name: string;
            type: components["schemas"]["ParameterType"];
            description: string;
            placeholder: string;
        };
        QueryPreviewResult: {
            success?: boolean;
            errorMessage?: null | string;
            /** Format: double */
            totalExecutionTimeMs?: number;
            dataSourcesInvolved?: string[];
            steps?: components["schemas"]["QueryPreviewStep"][];
            result?: null | components["schemas"]["QueryResultPage"];
            piiMasked?: boolean;
        };
        QueryPreviewStep: {
            /** Format: int32 */
            stepOrder?: number;
            stepName?: string;
            dataSourceName?: string;
            databaseEngine?: string;
            success?: boolean;
            errorMessage?: null | string;
            /** Format: double */
            executionTimeMs?: number;
            /** Format: int32 */
            totalRows?: number;
            previewRows?: Record<string, never>[];
        };
        QueryResultPage: {
            rows?: Record<string, never>[];
            /** Format: int32 */
            totalCount?: number;
            /** Format: int32 */
            pageCount?: number;
            /** Format: int32 */
            page?: number;
            /** Format: int32 */
            pageSize?: number;
            sortable?: boolean;
            sort?: null | string;
        };
        QueryStepData: {
            /** Format: int32 */
            stepId?: number;
            /** Format: int32 */
            stepOrder?: number;
            name?: string;
            description?: null | string;
            sqlValue?: string;
            /** Format: int32 */
            dataSourceId?: number;
            dataSourceName?: string;
            dataSourceType?: components["schemas"]["DataSourceType"];
            databaseEngineType?: null | components["schemas"]["DatabaseEngineType"];
            databaseEngineDescription?: null | string;
            parameters?: components["schemas"]["QueryStepParameterData"][];
        };
        QueryStepParameterData: {
            name?: string;
            type?: components["schemas"]["ParameterType"];
            description?: null | string;
            placeholder?: null | string;
        };
        QueryStepParameterSnapshot: {
            name?: string;
            type?: components["schemas"]["ParameterType"];
            description?: null | string;
            placeholder?: null | string;
        };
        QueryStepSnapshot: {
            /** Format: int32 */
            stepOrder?: number;
            sqlValue?: string;
            /** Format: int32 */
            dataSourceId?: number;
            dataSourceName?: string;
            name?: null | string;
            description?: null | string;
            parameters?: components["schemas"]["QueryStepParameterSnapshot"][];
        };
        QueryVersionDetail: {
            /** Format: int32 */
            id?: number;
            /** Format: int32 */
            versionNumber?: number;
            label?: null | string;
            status?: components["schemas"]["QueryVersionStatus"];
            name?: string;
            description?: null | string;
            finalQuery?: null | string;
            /** Format: date-time */
            createdTime?: string;
            createdByUserName?: null | string;
            changeSource?: null | string;
            changeReason?: null | string;
            steps?: components["schemas"]["QueryStepSnapshot"][];
        };
        QueryVersionDiff: {
            versionA?: components["schemas"]["QueryVersionDetail"];
            versionB?: components["schemas"]["QueryVersionDetail"];
            nameChanged?: boolean;
            descriptionChanged?: boolean;
            finalQueryChanged?: boolean;
            stepDiffs?: components["schemas"]["StepDiff"][];
        };
        /** @enum {integer} */
        QueryVersionStatus: QueryVersionStatus;
        QueryVersionSummary: {
            /** Format: int32 */
            id?: number;
            /** Format: int32 */
            versionNumber?: number;
            label?: null | string;
            status?: components["schemas"]["QueryVersionStatus"];
            name?: string;
            /** Format: date-time */
            createdTime?: string;
            createdByUserName?: null | string;
            changeSource?: null | string;
            changeReason?: null | string;
            /** Format: int32 */
            stepCount?: number;
        };
        QuestionAnswerBody: {
            question: string;
            answer: string;
            link?: null | string;
        };
        QuestionAnswerItem: {
            /** Format: int32 */
            id: number;
            question: string;
            answer: string;
            link: null | string;
            /** Format: date-time */
            updatedTime: string;
        };
        QuestionAnswerSaved: {
            /** Format: int32 */
            documentId: number;
            reindexFailed: boolean;
            indexingPending: boolean;
        };
        RecheckGroundingResult: {
            /** Format: int32 */
            projectId?: number;
            /** Format: int32 */
            goldenCasesChecked?: number;
            /** Format: int32 */
            patternsChecked?: number;
            refused?: components["schemas"]["GroundingRecheckItem"][];
        };
        RecipientDestinationView: {
            notificationType?: components["schemas"]["NotificationType"];
            destination?: string;
            headerNames?: string[];
            headers?: components["schemas"]["RecipientHeaderView"][];
            fingerprint?: null | string;
            unreadable?: boolean;
        };
        RecipientEntry: {
            /** Format: int32 */
            id?: number;
            name?: string;
            description?: null | string;
            destination?: null | string;
            /** Format: int32 */
            notificationType?: number;
            headersJson?: null | string;
            bodyTemplate?: null | string;
            secretsUnreadable?: boolean;
            /** Format: int32 */
            subscriptionCount?: number;
            definitionFingerprint?: null | string;
            headerFingerprints?: null | components["schemas"]["RecipientHeaderView"][];
            awaitingApproval?: boolean;
            /** Format: int32 */
            pendingApprovalRequestId?: null | number;
            lastApprovalDecision?: null | components["schemas"]["ChangeApprovalOutcome"];
        };
        RecipientHeaderView: {
            name?: string;
            fingerprint?: string;
        };
        RecordQueryFeedbackBody: {
            /** Format: int32 */
            signalId: number;
            verdict: components["schemas"]["McpUserVerdict"];
            correctedSql: null | string;
            note: null | string;
            reason?: null | components["schemas"]["McpFeedbackReason"];
        };
        RecordQueryFeedbackResult: {
            correctedSqlRecorded: boolean;
            correctedSqlNotRecordedReason: null | string;
            noteRecorded?: null | boolean;
        };
        RefineAiActorBody: {
            feedback: string;
        };
        RefineAiActorResult: {
            success?: boolean;
            /** Format: int32 */
            executionId?: number;
            phase?: components["schemas"]["AiActorExecutionPhase"];
            decisionSummary?: null | string;
            /** Format: int32 */
            queriesCreated?: number;
            /** Format: int32 */
            queriesRefined?: number;
            /** Format: int32 */
            subscriptionsCreated?: number;
            /** Format: int32 */
            tokensUsed?: number;
            /** Format: double */
            estimatedCost?: number;
            errorMessage?: null | string;
        };
        RejectAiActorPlanResult: {
            success?: boolean;
            /** Format: int32 */
            planId?: number;
        };
        RepositoryPartialScan: {
            /** Format: int32 */
            repositoryId: number;
            reasons: string[];
        };
        RequestPlanRevisionResult: {
            success?: boolean;
            /** Format: int32 */
            originalPlanId?: number;
            /** Format: int32 */
            newPlanId?: null | number;
            analysis?: null | string;
            findings?: string[];
            proposedActions?: components["schemas"]["ProposedAction"][];
            /** Format: int32 */
            tokensUsed?: number;
            /** Format: double */
            estimatedCost?: number;
            errorMessage?: null | string;
        };
        ResolveTaskBody: {
            resolutionNotes: null | string;
        };
        RestoreQueryVersionResponse: {
            /** Format: int32 */
            queryId: number;
            submittedForApproval: boolean;
            /** Format: int32 */
            supersededRequests: number;
        };
        ResumeAiActorResult: {
            success?: boolean;
            /** Format: int32 */
            actorId?: number;
        };
        RevokeEmbedGrantResult: {
            /** Format: int32 */
            id: number;
            /** Format: date-time */
            revokedTime: string;
            revoked: boolean;
        };
        RoleEntry: {
            /** Format: int32 */
            id: number;
            name: string;
            description: null | string;
            /** Format: int32 */
            level: number;
            isSystemRole: boolean;
            permission?: null | string;
        };
        RunEvalBody: {
            /** Format: int32 */
            projectId: null | number;
        };
        RunEvalResult: {
            /** Format: int32 */
            runId: number;
        };
        RunMcpToolCommand: {
            toolName: string;
            /** Format: int32 */
            projectId: number;
            arguments: null | Record<string, never>;
        };
        RunMcpToolResult: {
            text: string;
            isError: boolean;
        };
        RunMigrationJobResult: {
            /** Format: int32 */
            executionId: number;
            status: components["schemas"]["MigrationStatus"];
            /** Format: int32 */
            sourceRowsRead: number;
            /** Format: int32 */
            destinationRowsWritten: number;
            /** Format: int32 */
            rowsFailed: number;
            errorMessage: null | string;
        };
        ScanAllRepositoriesResult: {
            /** Format: int32 */
            scannedCount: number;
            errors: string[];
            partialScans?: components["schemas"]["RepositoryPartialScan"][];
        };
        /** @enum {integer} */
        SchemaRelationshipCardinality: SchemaRelationshipCardinality;
        SchemaRelationshipItem: {
            /** Format: int32 */
            id?: number;
            sourceSchema: string;
            sourceTable: string;
            sourceColumn: string;
            targetSchema: string;
            targetTable: string;
            targetColumn: string;
            label: string;
            origin?: components["schemas"]["SchemaRelationshipOrigin"];
            cardinality?: components["schemas"]["SchemaRelationshipCardinality"];
            /** Format: double */
            confidence?: number;
            isVerified?: boolean;
            /** Format: date-time */
            verifiedTime?: null | string;
            canCurate?: boolean;
        };
        /** @enum {integer} */
        SchemaRelationshipOrigin: SchemaRelationshipOrigin;
        SearchProjectMemberCandidatesResult: {
            candidates: components["schemas"]["MemberCandidate"][];
        };
        SecurityAuditEventItem: {
            /** Format: int32 */
            id?: number;
            /** Format: uuid */
            eventGuid?: string;
            /** Format: date-time */
            createdTime?: string;
            category?: string;
            action?: string;
            outcome?: string;
            actorKind?: string;
            /** Format: int32 */
            actorUserId?: null | number;
            /** Format: int32 */
            apiKeyId?: null | number;
            callerHash?: null | string;
            /** Format: int32 */
            projectId?: null | number;
            resourceType?: null | string;
            resourceId?: null | string;
            detailsJson?: null | string;
            traceId?: null | string;
            keyId?: string;
        };
        SecurityAuditEventVerdict: {
            /** Format: int32 */
            eventId: number;
            verdict: string;
        };
        SetAiActorOwnerBody: {
            /** Format: int32 */
            userId: number;
        };
        SetDataContractOwnerBody: {
            /** Format: int32 */
            userId: number;
        };
        SetDataSourceEnabledBody: {
            enabled: boolean;
        };
        SetDataSourceMigrationWritesBody: {
            allowMigrationWrites: boolean;
            /** @default false */
            force?: boolean;
        };
        SetKnowledgeSourceAudienceBody: {
            audience: null | components["schemas"]["DocumentAudience"];
            expectedAudience: null | components["schemas"]["DocumentAudience"];
        };
        SetKnowledgeSourceAudienceResult: {
            /** Format: int32 */
            knowledgeSourceId: number;
            audience: components["schemas"]["DocumentAudience"];
        };
        SetKnowledgeSourceEnabledBody: {
            enabled: boolean;
        };
        SetKnowledgeSourceStateResult: {
            /** Format: int32 */
            knowledgeSourceId: number;
            /** Format: date-time */
            disabledTime: null | string;
        };
        SetProjectAccessModeRequest: {
            requiresMembership: boolean;
        };
        SetProjectAccessModeResult: {
            /** Format: int32 */
            projectId: number;
            requiresMembership: boolean;
            sharedSourceProjects: components["schemas"]["SharedSourceProjectEntry"][];
        };
        SetProjectMemberRequest: {
            role: components["schemas"]["ProjectRole"];
        };
        SetProjectMemberResult: {
            /** Format: int32 */
            projectId: number;
            /** Format: int32 */
            userId: number;
            role: components["schemas"]["ProjectRole"];
            added: boolean;
        };
        SetQueryMcpToolRequest: {
            enabled: boolean;
            name: null | string;
            description: null | string;
        };
        SetQueryMcpToolResult: {
            /** Format: int32 */
            queryId: number;
            enabled: boolean;
            name: null | string;
            description: null | string;
            toolName: null | string;
            /** Format: int32 */
            runnableVersionNumber: null | number;
            issue: null | string;
        };
        SetSubscriptionOwnerBody: {
            /** Format: int32 */
            userId: number;
        };
        SetSubscriptionSlaBody: {
            /** Format: int32 */
            slaHours: null | number;
        };
        SetTaskPriorityBody: {
            priority: components["schemas"]["TaskPriority"];
        };
        SetUserRolesBody: {
            roleIds: number[];
            /** @default false */
            force?: boolean;
        };
        SharedSourceGuardrail: {
            setting: string;
            value: string;
            /** Format: int32 */
            projectId: number;
            projectName: string;
        };
        SharedSourceGuardrailsEntry: {
            /** Format: int32 */
            dataSourceId: number;
            dataSourceName: string;
            guardrails: components["schemas"]["SharedSourceGuardrail"][];
        };
        SharedSourceProjectEntry: {
            /** Format: int32 */
            projectId: number;
            name: string;
            requiresMembership: boolean;
            sharedDataSourceIds: number[];
            projectAdminNames: string[];
        };
        SnoozeTaskBody: {
            /** Format: date-time */
            snoozeUntil: null | string;
        };
        SsoConfigResponse: {
            enabled: boolean;
            localLoginEnabled: boolean;
        };
        StepDiff: {
            /** Format: int32 */
            stepOrder?: number;
            diffType?: components["schemas"]["StepDiffType"];
            stepA?: null | components["schemas"]["QueryStepSnapshot"];
            stepB?: null | components["schemas"]["QueryStepSnapshot"];
        };
        /** @enum {integer} */
        StepDiffType: StepDiffType;
        SubscriptionDetail: {
            /** Format: int32 */
            id: number;
            /** Format: int32 */
            queryId: number;
            queryName: string;
            status: string;
            cronExpression: string;
            cronDescription: string;
            /** Format: date-time */
            cronNextAt: null | string;
            /** Format: int32 */
            aiActorId: null | number;
            aiActorName: null | string;
            /** Format: int32 */
            maxRows: null | number;
            /** Format: int32 */
            minimumRowCount: null | number;
            includeAttachment: boolean;
            resultAttachmentType: null | components["schemas"]["FileType"];
            showQuery: boolean;
            /** Format: int32 */
            timeoutSeconds: null | number;
            storeResults: boolean;
            createTasks: boolean;
            notificationTrigger: components["schemas"]["NotificationTrigger"];
            parameters: components["schemas"]["SubscriptionDetailParameter"][];
            recipients: components["schemas"]["SubscriptionDetailRecipient"][];
            anomalyConfig: null | components["schemas"]["SubscriptionDetailAnomalyConfig"];
            hasOwner: boolean;
            ownerDisplayName: null | string;
            ownerNotAuthorized: boolean;
            /** @default false */
            notApproved?: boolean;
        };
        SubscriptionDetailAnomalyConfig: {
            enabled: boolean;
            detectionMethod: components["schemas"]["AnomalyDetectionMethod"];
            sensitivity: components["schemas"]["AnomalySensitivity"];
            /** Format: int32 */
            lookbackDays: number;
            alertOnIncrease: boolean;
            alertOnDecrease: boolean;
            /** Format: int32 */
            minimumDataPoints: number;
        };
        SubscriptionDetailParameter: {
            queryPlaceholder: null | string;
            value: null | string;
        };
        SubscriptionDetailRecipient: {
            /** Format: int32 */
            id: number;
            name: string;
            description: null | string;
            destination: null | string;
            notificationType: components["schemas"]["NotificationType"];
            awaitingApproval?: boolean;
            /** Format: int32 */
            pendingApprovalRequestId?: null | number;
            lastApprovalDecision?: null | components["schemas"]["ChangeApprovalOutcome"];
        };
        SubscriptionEntry: {
            /** Format: int32 */
            id?: number;
            /** Format: int32 */
            queryId?: number;
            queryName?: string;
            cronExpression?: string;
            /** Format: int32 */
            recipientCount?: number;
            recipientNames?: string[];
            /** Format: int32 */
            aiActorId?: null | number;
            aiActorName?: null | string;
            createTasks?: boolean;
            storeResults?: boolean;
        };
        SubscriptionListData: {
            /** Format: int32 */
            subscriptionId?: number;
            /** Format: date-time */
            createdTime?: string;
            name?: string;
            subscribers?: string;
            cronExpression?: string;
        };
        TableMetadataDto: {
            schemaName: string;
            tableName: string;
            columns: components["schemas"]["ColumnMetadataDto"][];
            indexes: components["schemas"]["IndexMetadataDto"][];
            description: null | string;
        };
        TaskCommentItem: {
            /** Format: int32 */
            id: number;
            content: string;
            userName: null | string;
            /** Format: date-time */
            createdAt: string;
        };
        TaskCommentsResult: {
            /** Format: int32 */
            taskId: number;
            comments: components["schemas"]["TaskCommentItem"][];
        };
        TaskDetailResult: {
            /** Format: int32 */
            id: number;
            /** Format: int32 */
            queryId: number;
            queryName: string;
            /** Format: int32 */
            subscriptionId: number;
            subscriptionName: string;
            subscriptionDescription: null | string;
            /** Format: int32 */
            latestResultCount: number;
            /** Format: int32 */
            notificationCount: number;
            /** Format: date-time */
            lastNotificationAt: null | string;
            /** Format: date-time */
            createdAt: string;
            resolved: boolean;
            /** Format: date-time */
            resolvedAt: null | string;
            resolvedByUserName: null | string;
            resolutionNotes: null | string;
            /** Format: int32 */
            aiActorId: null | number;
            aiActorName: null | string;
            /** Format: date-time */
            lastExecutionAt: null | string;
            cronExpression: null | string;
            priority: components["schemas"]["TaskPriority"];
            hasAssignee: boolean;
            assigneeUserName: null | string;
            assignedToCaller: boolean;
            /** Format: date-time */
            snoozedUntil: null | string;
            /** Format: int32 */
            slaHours: null | number;
            /** Format: int32 */
            watcherCount: number;
            isWatching: boolean;
            hasOwner: boolean;
            ownerDisplayName: null | string;
        };
        TaskEntry: {
            /** Format: int32 */
            id: number;
            subscriptionName: string;
            queryName: string;
            /** Format: int32 */
            latestResultCount: number;
            /** Format: int32 */
            notificationCount: number;
            /** Format: int32 */
            executionCount: number;
            /** Format: int32 */
            uniqueResultCounts: number;
            /** Format: date-time */
            createdAt: string;
            resolved: boolean;
            /** Format: date-time */
            resolvedAt: null | string;
            resolvedByUserName: null | string;
            /** Format: int32 */
            aiActorId: null | number;
            aiActorName: null | string;
        };
        TaskExecutionItem: {
            /** Format: int32 */
            id: number;
            /** Format: date-time */
            executedAt: string;
            /** Format: double */
            durationMs: number;
            /** Format: int32 */
            rowCount: number;
            status: string;
        };
        TaskExecutionsResult: {
            /** Format: int32 */
            taskId: number;
            executions: components["schemas"]["TaskExecutionItem"][];
        };
        /** @enum {integer} */
        TaskPriority: TaskPriority;
        TaskRelatedItem: {
            /** Format: int32 */
            id: number;
            /** Format: date-time */
            createdAt: string;
            /** Format: int32 */
            latestResultCount: number;
            resolved: boolean;
            /** Format: date-time */
            resolvedAt: null | string;
        };
        TaskRelatedResult: {
            /** Format: int32 */
            taskId: number;
            related: components["schemas"]["TaskRelatedItem"][];
        };
        TaskResultHistoryItem: {
            /** Format: date-time */
            sampledAt: string;
            /** Format: int32 */
            resultCount: number;
        };
        TaskResultHistoryResult: {
            /** Format: int32 */
            taskId: number;
            points: components["schemas"]["TaskResultHistoryItem"][];
        };
        TestDataSourceConnectionCommand: {
            name: null | string;
            dataSourceType: components["schemas"]["DataSourceType"];
            databaseEngineType: null | components["schemas"]["DatabaseEngineType"];
            connectionString: string;
        };
        TestDataSourceConnectionResult: {
            success: boolean;
            message: string;
        };
        TestKnowledgeSourceBody: {
            baseUrl?: null | string;
            spaceKeys?: null | string[];
            email?: null | string;
            apiToken?: null | string;
        };
        TestKnowledgeSourceResult: {
            success: boolean;
            status: string;
        };
        TestLlmConnectionCommand: {
            llmProvider: null | components["schemas"]["AiProvider"];
            llmModel: null | string;
            llmRegion: null | string;
            llmBedrockAuthMode: components["schemas"]["BedrockAuthMode"];
            llmApiKey: null | string;
            llmEndpoint: null | string;
            llmSessionToken: null | string;
            llmAwsAccessKeyId: null | string;
            llmAwsSecretAccessKey: null | string;
        };
        TestLlmConnectionResult: {
            ok: boolean;
            /** Format: int64 */
            latencyMs: null | number;
            model: null | string;
            error: null | string;
            sample?: null | string;
        };
        TestWebsiteSourceBody: {
            baseUrl?: null | string;
            mode?: null | components["schemas"]["WebsiteReadMode"];
        };
        ToggleQueryLockRequest: {
            lock: boolean;
        };
        ToggleQueryLockResult: {
            success?: boolean;
            /** Format: int32 */
            queryId?: number;
            isLocked?: boolean;
            message?: null | string;
            errorMessage?: null | string;
        };
        UnlinkProjectDataSourceResult: {
            /** Format: int32 */
            projectId: number;
            /** Format: int32 */
            dataSourceId: number;
            leftUnlinked: boolean;
        };
        UpdateAdminSettingsCommand: {
            baseUrl: null | string;
            llmProvider: null | components["schemas"]["AiProvider"];
            llmModel: null | string;
            llmFastModel: null | string;
            llmRegion: null | string;
            llmBedrockAuthMode: components["schemas"]["BedrockAuthMode"];
            llmApiKey: null | string;
            llmEndpoint: null | string;
            llmSessionToken: null | string;
            llmAwsAccessKeyId: null | string;
            llmAwsSecretAccessKey: null | string;
            /** Format: int32 */
            llmMaxConcurrentRequests: number;
            /** Format: int32 */
            llmTokensPerMinute: number;
            /** Format: int32 */
            llmRequestsPerMinute: number;
            /** Format: double */
            llmMonthlyBudget: number;
            llmRateLimitsEnabled?: null | boolean;
        };
        UpdateDataContractBody: {
            /** Format: int32 */
            dataSourceId: number;
            schemaName: string;
            tableName: string;
            name: string;
            description: null | string;
            cronExpression: string;
            isEnabled: boolean;
            alertOnFailure: boolean;
            /** Format: int32 */
            failureThresholdScore: number;
            rules: components["schemas"]["DataContractRuleData"][];
            recipientIds: null | number[];
        };
        UpdateDataSourceBody: {
            name: string;
            databaseEngineType: null | components["schemas"]["DatabaseEngineType"];
            connectionString: null | string;
            metadataLoadingEnabled?: null | boolean;
            /** Format: int32 */
            metadataMaxTables?: null | number;
            /** Format: int32 */
            metadataMaxColumnsPerTable?: null | number;
            metadataLoadTableNamesOnly?: null | boolean;
            metadataExcludeSchemas?: null | string[];
            metadataIncludeSchemas?: null | string[];
            /** @default false */
            confirmTargetChange?: boolean;
        };
        UpdateDocumentationSectionRequest: {
            content: string;
            /** @default false */
            releaseToGenerated?: boolean;
        };
        UpdateGlossaryTermBody: {
            /** Format: int32 */
            dataSourceId: null | number;
            term: null | string;
            synonyms: null | string;
            definition: null | string;
            targetSchema: null | string;
            targetTable: null | string;
            targetColumn: null | string;
            metricExpression: null | string;
            isActive: null | boolean;
        };
        UpdateGoldenCaseBody: {
            question: null | string;
            goldSql: null | string;
            isActive: null | boolean;
            notes: null | string;
        };
        UpdateKnowledgeSourceResult: {
            /** Format: int32 */
            knowledgeSourceId: number;
            changed: boolean;
        };
        UpdateMcpCallerGrantsCommand: {
            groupProjects: null | components["schemas"]["McpGroupProjectsConfiguration"][];
            accessMappings: null | components["schemas"]["McpAccessMappingConfiguration"][];
            /** Format: int32 */
            expectedVersion: number;
        };
        UpdateMcpProjectSettingsBody: {
            data: components["schemas"]["McpProjectSettingsData"];
        };
        UpdateMcpSettingsBody: {
            data: components["schemas"]["McpSettingsData"];
        };
        UpdatePatternStatusBody: {
            newStatus: components["schemas"]["McpPatternStatus"];
            reviewedContentHash: string;
        };
        UpdatePushSourceBody: {
            name: string;
            apiKeyIds: number[];
        };
        UpdatePushSourceResult: {
            /** Format: int32 */
            knowledgeSourceId: number;
            changed: boolean;
        };
        UpdateQueryFolderRequest: {
            name: string;
            description: null | string;
        };
        UpdateQueryResult: {
            /** Format: int32 */
            queryId: number;
            success: boolean;
            message?: null | string;
        };
        UpdateRecipientBody: {
            name: string;
            description: null | string;
            destination: null | string;
            /** Format: int32 */
            notificationType: number;
            headersJson: null | string;
            bodyTemplate: null | string;
        };
        UpdateRepositoryTokenRequest: {
            accessToken: null | string;
        };
        UpdateSchemaRelationshipBody: {
            label: null | string;
            cardinality: components["schemas"]["SchemaRelationshipCardinality"];
        };
        UpdateSchemaRelationshipResult: {
            isVerified: boolean;
        };
        UpdateUserBody: {
            userName: string;
            email: null | string;
            displayName: null | string;
            isEnabled: boolean;
        };
        UpdateWebsiteSourceResult: {
            /** Format: int32 */
            knowledgeSourceId: number;
            changed: boolean;
        };
        UploadedDocumentItem: {
            /** Format: int32 */
            id: number;
            fileName: string;
            title: string;
            /** Format: int32 */
            contentBytes?: null | number;
            /** Format: date-time */
            uploadedTime: string;
        };
        UserEntry: {
            /** Format: int32 */
            id?: number;
            userName?: string;
            email?: null | string;
            displayName?: null | string;
            isInternalUser?: boolean;
            isSuperAdmin?: boolean;
            isEnabled?: boolean;
            /** Format: date-time */
            lastLoginAt?: null | string;
            roles?: components["schemas"]["UserRoleEntry"][];
        };
        UserRoleEntry: {
            /** Format: int32 */
            id: number;
            name: string;
            /** Format: int32 */
            level: number;
            /** @default false */
            fromIdentityProvider?: boolean;
            /** @default true */
            canRemove?: boolean;
            /** @default false */
            canForceRemove?: boolean;
            /** @default false */
            fromHost?: boolean;
        };
        UserSettingsView: {
            userName: string;
            email: null | string;
            displayName: null | string;
            isInternalUser: boolean;
            roles: string[];
        };
        VerifySchemaRelationshipBody: {
            isVerified: boolean;
            reviewedLabel: null | string;
            reviewedCardinality: null | components["schemas"]["SchemaRelationshipCardinality"];
        };
        VerifySecurityAuditCommand: {
            /** Format: date-time */
            from: null | string;
            /** Format: date-time */
            to: null | string;
            eventIds?: null | number[];
        };
        VerifySecurityAuditResult: {
            /** Format: int32 */
            checkedCount: number;
            /** Format: int32 */
            intactCount: number;
            /** Format: int32 */
            modifiedCount: number;
            /** Format: int32 */
            unknownKeyCount: number;
            failedEventIds: number[];
            /** Format: int32 */
            outOfRangeCount?: number;
            outcome?: string;
            verdicts?: null | components["schemas"]["SecurityAuditEventVerdict"][];
        };
        /** @enum {integer} */
        WebsiteReadMode: WebsiteReadMode;
        WebsiteSourceBody: {
            name: string;
            baseUrl: string;
            mode: components["schemas"]["WebsiteReadMode"];
        };
    };
    responses: never;
    parameters: never;
    requestBodies: never;
    headers: never;
    pathItems: never;
}
export type AddSubscriptionRecipientsBody = components['schemas']['AddSubscriptionRecipientsBody'];
export type AddTaskCommentBody = components['schemas']['AddTaskCommentBody'];
export type AddTaskCommentResult = components['schemas']['AddTaskCommentResult'];
export type AdminApiKeyEntry = components['schemas']['AdminApiKeyEntry'];
export type AdminRoleGrantView = components['schemas']['AdminRoleGrantView'];
export type AdminSettingHistoryEntry = components['schemas']['AdminSettingHistoryEntry'];
export type AdminSettingsView = components['schemas']['AdminSettingsView'];
export type AiActorExecutionInfo = components['schemas']['AiActorExecutionInfo'];
export type AiActorListItem = components['schemas']['AiActorListItem'];
export type AiActorPlanDecisionBody = components['schemas']['AiActorPlanDecisionBody'];
export type AiActorPlanRejectBody = components['schemas']['AiActorPlanRejectBody'];
export type AiActorPlanRevisionBody = components['schemas']['AiActorPlanRevisionBody'];
export type AiActorQueryInfo = components['schemas']['AiActorQueryInfo'];
export type AiActorSubscriptionInfo = components['schemas']['AiActorSubscriptionInfo'];
export type AnomalyChartPointDto = components['schemas']['AnomalyChartPointDto'];
export type AnomalySparklinePoint = components['schemas']['AnomalySparklinePoint'];
export type ApiKeyEntry = components['schemas']['ApiKeyEntry'];
export type ApprovalRequestDetail = components['schemas']['ApprovalRequestDetail'];
export type ApprovalRequestSummary = components['schemas']['ApprovalRequestSummary'];
export type ApproveAiActorPlanResult = components['schemas']['ApproveAiActorPlanResult'];
export type ApproveRejectRequest = components['schemas']['ApproveRejectRequest'];
export type ArchiveAiActorResult = components['schemas']['ArchiveAiActorResult'];
export type AssignTaskBody = components['schemas']['AssignTaskBody'];
export type BackgroundTaskStatus = components['schemas']['BackgroundTaskStatus'];
export type BackgroundTaskTicket = components['schemas']['BackgroundTaskTicket'];
export type BuildInfoResponse = components['schemas']['BuildInfoResponse'];
export type ChangeApprovalDetail = components['schemas']['ChangeApprovalDetail'];
export type ChangeApprovalOutcome = components['schemas']['ChangeApprovalOutcome'];
export type ChangeApprovalProject = components['schemas']['ChangeApprovalProject'];
export type ChangeApprovalSummary = components['schemas']['ChangeApprovalSummary'];
export type ChangeDecisionRequest = components['schemas']['ChangeDecisionRequest'];
export type ChangeOwnPasswordCommand = components['schemas']['ChangeOwnPasswordCommand'];
export type ColumnForeignKeyReference = components['schemas']['ColumnForeignKeyReference'];
export type ColumnMetadataDto = components['schemas']['ColumnMetadataDto'];
export type ControlTowerAnomaly = components['schemas']['ControlTowerAnomaly'];
export type ControlTowerExecutionItem = components['schemas']['ControlTowerExecutionItem'];
export type ControlTowerOpenTask = components['schemas']['ControlTowerOpenTask'];
export type ControlTowerStatistics = components['schemas']['ControlTowerStatistics'];
export type ControlTowerSubscriptionDetail = components['schemas']['ControlTowerSubscriptionDetail'];
export type ControlTowerSubscriptionHealthData = components['schemas']['ControlTowerSubscriptionHealthData'];
export type CreateAiActorCommand = components['schemas']['CreateAiActorCommand'];
export type CreateAiActorResult = components['schemas']['CreateAiActorResult'];
export type CreateApiKeyCommand = components['schemas']['CreateApiKeyCommand'];
export type CreateApiKeyResult = components['schemas']['CreateApiKeyResult'];
export type CreateDataContractCommand = components['schemas']['CreateDataContractCommand'];
export type CreateDataContractResult = components['schemas']['CreateDataContractResult'];
export type CreateDataSourceCommand = components['schemas']['CreateDataSourceCommand'];
export type CreateDataSourceResult = components['schemas']['CreateDataSourceResult'];
export type CreateEmbedGrantBody = components['schemas']['CreateEmbedGrantBody'];
export type CreateEmbedGrantResult = components['schemas']['CreateEmbedGrantResult'];
export type CreateExternalUserCommand = components['schemas']['CreateExternalUserCommand'];
export type CreateGlossaryTermBody = components['schemas']['CreateGlossaryTermBody'];
export type CreateGlossaryTermResult = components['schemas']['CreateGlossaryTermResult'];
export type CreateInternalUserCommand = components['schemas']['CreateInternalUserCommand'];
export type CreateKnowledgeSourceResult = components['schemas']['CreateKnowledgeSourceResult'];
export type CreateMigrationJobCommand = components['schemas']['CreateMigrationJobCommand'];
export type CreateMigrationJobResult = components['schemas']['CreateMigrationJobResult'];
export type CreateProjectCommand = components['schemas']['CreateProjectCommand'];
export type CreateProjectResult = components['schemas']['CreateProjectResult'];
export type CreatePushSourceBody = components['schemas']['CreatePushSourceBody'];
export type CreatePushSourceResult = components['schemas']['CreatePushSourceResult'];
export type CreateQueryBody = components['schemas']['CreateQueryBody'];
export type CreateQueryFolderCommand = components['schemas']['CreateQueryFolderCommand'];
export type CreateQueryFolderResult = components['schemas']['CreateQueryFolderResult'];
export type CreateQueryResult = components['schemas']['CreateQueryResult'];
export type CreateRecipientCommand = components['schemas']['CreateRecipientCommand'];
export type CreateRecipientResult = components['schemas']['CreateRecipientResult'];
export type CreateSchemaRelationshipBody = components['schemas']['CreateSchemaRelationshipBody'];
export type CreateSchemaRelationshipResult = components['schemas']['CreateSchemaRelationshipResult'];
export type CreateSubscriptionAnomalyConfig = components['schemas']['CreateSubscriptionAnomalyConfig'];
export type CreateSubscriptionCommand = components['schemas']['CreateSubscriptionCommand'];
export type CreateSubscriptionParameter = components['schemas']['CreateSubscriptionParameter'];
export type CreateSubscriptionResult = components['schemas']['CreateSubscriptionResult'];
export type CreateSuperAdminRequest = components['schemas']['CreateSuperAdminRequest'];
export type CreateUploadSourceBody = components['schemas']['CreateUploadSourceBody'];
export type CreateUploadSourceResult = components['schemas']['CreateUploadSourceResult'];
export type CreateWebsiteSourceResult = components['schemas']['CreateWebsiteSourceResult'];
export type CurrentPermissionsResponse = components['schemas']['CurrentPermissionsResponse'];
export type CurrentUserResponse = components['schemas']['CurrentUserResponse'];
export type CustomSqlRulesView = components['schemas']['CustomSqlRulesView'];
export type CustomSqlRuleView = components['schemas']['CustomSqlRuleView'];
export type DatabaseMetadataSnapshot = components['schemas']['DatabaseMetadataSnapshot'];
export type DataContractData = components['schemas']['DataContractData'];
export type DataContractRecipientData = components['schemas']['DataContractRecipientData'];
export type DataContractRuleData = components['schemas']['DataContractRuleData'];
export type DataQualityEvaluationData = components['schemas']['DataQualityEvaluationData'];
export type DataQualityOverviewData = components['schemas']['DataQualityOverviewData'];
export type DataQualityRuleResultData = components['schemas']['DataQualityRuleResultData'];
export type DataQualityScoreData = components['schemas']['DataQualityScoreData'];
export type DataSourceApproval = components['schemas']['DataSourceApproval'];
export type DataSourceConnectionView = components['schemas']['DataSourceConnectionView'];
export type DataSourceEditSettings = components['schemas']['DataSourceEditSettings'];
export type DataSourceEntry = components['schemas']['DataSourceEntry'];
export type DataSourceProjectChip = components['schemas']['DataSourceProjectChip'];
export type DeleteMigrationJobResult = components['schemas']['DeleteMigrationJobResult'];
export type DescribeTableColumnsBody = components['schemas']['DescribeTableColumnsBody'];
export type DescribeTableColumnsResult = components['schemas']['DescribeTableColumnsResult'];
export type DescriptionItem = components['schemas']['DescriptionItem'];
export type DocumentationPatchEntry = components['schemas']['DocumentationPatchEntry'];
export type DocumentUploadForm = components['schemas']['DocumentUploadForm'];
export type EmbedGrantListItem = components['schemas']['EmbedGrantListItem'];
export type EvalResultItem = components['schemas']['EvalResultItem'];
export type EvalRunListItem = components['schemas']['EvalRunListItem'];
export type ExecuteAiActorThinkCycleResult = components['schemas']['ExecuteAiActorThinkCycleResult'];
export type ExecutedActionInfo = components['schemas']['ExecutedActionInfo'];
export type ExecuteQueryPreviewRequest = components['schemas']['ExecuteQueryPreviewRequest'];
export type ExecuteStepPreviewRequest = components['schemas']['ExecuteStepPreviewRequest'];
export type ExecutionLogEntry = components['schemas']['ExecutionLogEntry'];
export type ExecutionTimeDataPoint = components['schemas']['ExecutionTimeDataPoint'];
export type ExternalLoginResponse = components['schemas']['ExternalLoginResponse'];
export type GenerateProjectDocumentationResult = components['schemas']['GenerateProjectDocumentationResult'];
export type GetAdminSettingsResult = components['schemas']['GetAdminSettingsResult'];
export type GetAiActorDetailsResult = components['schemas']['GetAiActorDetailsResult'];
export type GetAiActorPlanResult = components['schemas']['GetAiActorPlanResult'];
export type GetControlTowerStatisticsResult = components['schemas']['GetControlTowerStatisticsResult'];
export type GetControlTowerSubscriptionDetailResult = components['schemas']['GetControlTowerSubscriptionDetailResult'];
export type GetEvaluationHistoryResult = components['schemas']['GetEvaluationHistoryResult'];
export type GetExecutionUptimeResult = components['schemas']['GetExecutionUptimeResult'];
export type GetHomeActivityResult = components['schemas']['GetHomeActivityResult'];
export type GetHomeMigrationSummaryResult = components['schemas']['GetHomeMigrationSummaryResult'];
export type GetHomeTaskSummaryResult = components['schemas']['GetHomeTaskSummaryResult'];
export type GetHomeTrendsResult = components['schemas']['GetHomeTrendsResult'];
export type GetHostToolsResult = components['schemas']['GetHostToolsResult'];
export type GetImportedDocumentResult = components['schemas']['GetImportedDocumentResult'];
export type GetImportedDocumentsResult = components['schemas']['GetImportedDocumentsResult'];
export type GetLlmProvidersResult = components['schemas']['GetLlmProvidersResult'];
export type GetMcpAuditLogsResult = components['schemas']['GetMcpAuditLogsResult'];
export type GetMcpCallerConfigurationResult = components['schemas']['GetMcpCallerConfigurationResult'];
export type GetMcpCallerGrantsResult = components['schemas']['GetMcpCallerGrantsResult'];
export type GetMcpDeploymentLocksResult = components['schemas']['GetMcpDeploymentLocksResult'];
export type GetMcpProjectSettingsResult = components['schemas']['GetMcpProjectSettingsResult'];
export type GetMcpSettingsResult = components['schemas']['GetMcpSettingsResult'];
export type GetMcpToolsResult = components['schemas']['GetMcpToolsResult'];
export type GetNotificationDetailResult = components['schemas']['GetNotificationDetailResult'];
export type GetPendingPlanCountResult = components['schemas']['GetPendingPlanCountResult'];
export type GetPendingPlansResult = components['schemas']['GetPendingPlansResult'];
export type GetProjectDetailResult = components['schemas']['GetProjectDetailResult'];
export type GetProjectDocumentationResult = components['schemas']['GetProjectDocumentationResult'];
export type GetProjectMcpContextResult = components['schemas']['GetProjectMcpContextResult'];
export type GetQueryFoldersResult = components['schemas']['GetQueryFoldersResult'];
export type GetRolesResult = components['schemas']['GetRolesResult'];
export type GetSchemaHealthResult = components['schemas']['GetSchemaHealthResult'];
export type GetSubscriptionAnomalyChartResult = components['schemas']['GetSubscriptionAnomalyChartResult'];
export type GetSubscriptionDetailResult = components['schemas']['GetSubscriptionDetailResult'];
export type GetUserSettingsResult = components['schemas']['GetUserSettingsResult'];
export type GlossaryTermItem = components['schemas']['GlossaryTermItem'];
export type GoldenCandidateItem = components['schemas']['GoldenCandidateItem'];
export type GoldenCaseItem = components['schemas']['GoldenCaseItem'];
export type GroundingRecheckItem = components['schemas']['GroundingRecheckItem'];
export type HomeActivityItem = components['schemas']['HomeActivityItem'];
export type HomePerfBucket = components['schemas']['HomePerfBucket'];
export type HostEndpointToolArgument = components['schemas']['HostEndpointToolArgument'];
export type HostEndpointToolDetail = components['schemas']['HostEndpointToolDetail'];
export type HostEndpointToolInventory = components['schemas']['HostEndpointToolInventory'];
export type IFormFile = components['schemas']['IFormFile'];
export type ImportedDocumentContent = components['schemas']['ImportedDocumentContent'];
export type ImportedDocumentSummary = components['schemas']['ImportedDocumentSummary'];
export type IndexMetadataDto = components['schemas']['IndexMetadataDto'];
export type InstructDocumentationRequest = components['schemas']['InstructDocumentationRequest'];
export type InstructDocumentationResult = components['schemas']['InstructDocumentationResult'];
export type IssueEmbedTokenBody = components['schemas']['IssueEmbedTokenBody'];
export type KnowledgeGapBody = components['schemas']['KnowledgeGapBody'];
export type KnowledgeSourceBody = components['schemas']['KnowledgeSourceBody'];
export type KnowledgeSourceItem = components['schemas']['KnowledgeSourceItem'];
export type KnowledgeSuggestionBody = components['schemas']['KnowledgeSuggestionBody'];
export type KnowledgeSuggestionItem = components['schemas']['KnowledgeSuggestionItem'];
export type LearnedPatternEntry = components['schemas']['LearnedPatternEntry'];
export type LearningStatsResult = components['schemas']['LearningStatsResult'];
export type LinkProjectDataSourcesRequest = components['schemas']['LinkProjectDataSourcesRequest'];
export type LinkProjectDataSourcesResult = components['schemas']['LinkProjectDataSourcesResult'];
export type LlmConnectionView = components['schemas']['LlmConnectionView'];
export type LlmCredentialView = components['schemas']['LlmCredentialView'];
export type LlmProviderInfo = components['schemas']['LlmProviderInfo'];
export type LoginRequest = components['schemas']['LoginRequest'];
export type LoginResponse = components['schemas']['LoginResponse'];
export type McpAccessMappingConfiguration = components['schemas']['McpAccessMappingConfiguration'];
export type McpAccessMappingProject = components['schemas']['McpAccessMappingProject'];
export type McpAuditLogItem = components['schemas']['McpAuditLogItem'];
export type McpAuditStatementItem = components['schemas']['McpAuditStatementItem'];
export type McpCallerGrantSet = components['schemas']['McpCallerGrantSet'];
export type McpDeploymentLock = components['schemas']['McpDeploymentLock'];
export type McpGroupProjectsConfiguration = components['schemas']['McpGroupProjectsConfiguration'];
export type McpHostClaimMappingConfiguration = components['schemas']['McpHostClaimMappingConfiguration'];
export type McpOidcCallerConfiguration = components['schemas']['McpOidcCallerConfiguration'];
export type McpOverviewBuiltInTool = components['schemas']['McpOverviewBuiltInTool'];
export type McpOverviewResult = components['schemas']['McpOverviewResult'];
export type McpOverviewSavedQuery = components['schemas']['McpOverviewSavedQuery'];
export type McpProjectSettingsData = components['schemas']['McpProjectSettingsData'];
export type McpSettingsData = components['schemas']['McpSettingsData'];
export type McpSystemCallerConfiguration = components['schemas']['McpSystemCallerConfiguration'];
export type McpUserCallerConfiguration = components['schemas']['McpUserCallerConfiguration'];
export type MemberCandidate = components['schemas']['MemberCandidate'];
export type MigrationExecutionDto = components['schemas']['MigrationExecutionDto'];
export type MigrationJobDefinitionView = components['schemas']['MigrationJobDefinitionView'];
export type MigrationJobListItem = components['schemas']['MigrationJobListItem'];
export type MoveQueryToFolderRequest = components['schemas']['MoveQueryToFolderRequest'];
export type NotificationDetailEntry = components['schemas']['NotificationDetailEntry'];
export type NotificationEntry = components['schemas']['NotificationEntry'];
export type NotificationStatisticsEntry = components['schemas']['NotificationStatisticsEntry'];
export type OwnedResourceItem = components['schemas']['OwnedResourceItem'];
export type PagedListOfAdminApiKeyEntry = components['schemas']['PagedListOfAdminApiKeyEntry'];
export type PagedListOfAiActorListItem = components['schemas']['PagedListOfAiActorListItem'];
export type PagedListOfApiKeyEntry = components['schemas']['PagedListOfApiKeyEntry'];
export type PagedListOfApprovalRequestSummary = components['schemas']['PagedListOfApprovalRequestSummary'];
export type PagedListOfChangeApprovalSummary = components['schemas']['PagedListOfChangeApprovalSummary'];
export type PagedListOfControlTowerSubscriptionHealthData = components['schemas']['PagedListOfControlTowerSubscriptionHealthData'];
export type PagedListOfDataContractData = components['schemas']['PagedListOfDataContractData'];
export type PagedListOfDataQualityOverviewData = components['schemas']['PagedListOfDataQualityOverviewData'];
export type PagedListOfDataSourceEntry = components['schemas']['PagedListOfDataSourceEntry'];
export type PagedListOfDescriptionItem = components['schemas']['PagedListOfDescriptionItem'];
export type PagedListOfDocumentationPatchEntry = components['schemas']['PagedListOfDocumentationPatchEntry'];
export type PagedListOfEmbedGrantListItem = components['schemas']['PagedListOfEmbedGrantListItem'];
export type PagedListOfEvalResultItem = components['schemas']['PagedListOfEvalResultItem'];
export type PagedListOfExecutionLogEntry = components['schemas']['PagedListOfExecutionLogEntry'];
export type PagedListOfGlossaryTermItem = components['schemas']['PagedListOfGlossaryTermItem'];
export type PagedListOfGoldenCandidateItem = components['schemas']['PagedListOfGoldenCandidateItem'];
export type PagedListOfGoldenCaseItem = components['schemas']['PagedListOfGoldenCaseItem'];
export type PagedListOfKnowledgeSourceItem = components['schemas']['PagedListOfKnowledgeSourceItem'];
export type PagedListOfKnowledgeSuggestionItem = components['schemas']['PagedListOfKnowledgeSuggestionItem'];
export type PagedListOfLearnedPatternEntry = components['schemas']['PagedListOfLearnedPatternEntry'];
export type PagedListOfMcpOverviewSavedQuery = components['schemas']['PagedListOfMcpOverviewSavedQuery'];
export type PagedListOfMigrationExecutionDto = components['schemas']['PagedListOfMigrationExecutionDto'];
export type PagedListOfMigrationJobListItem = components['schemas']['PagedListOfMigrationJobListItem'];
export type PagedListOfNotificationEntry = components['schemas']['PagedListOfNotificationEntry'];
export type PagedListOfOwnedResourceItem = components['schemas']['PagedListOfOwnedResourceItem'];
export type PagedListOfProjectMemberEntry = components['schemas']['PagedListOfProjectMemberEntry'];
export type PagedListOfProjectSummaryEntry = components['schemas']['PagedListOfProjectSummaryEntry'];
export type PagedListOfQueryChangeHistoryItem = components['schemas']['PagedListOfQueryChangeHistoryItem'];
export type PagedListOfQueryFeedbackItem = components['schemas']['PagedListOfQueryFeedbackItem'];
export type PagedListOfQueryFolderData = components['schemas']['PagedListOfQueryFolderData'];
export type PagedListOfQueryListItem = components['schemas']['PagedListOfQueryListItem'];
export type PagedListOfQueryVersionSummary = components['schemas']['PagedListOfQueryVersionSummary'];
export type PagedListOfQuestionAnswerItem = components['schemas']['PagedListOfQuestionAnswerItem'];
export type PagedListOfRecipientEntry = components['schemas']['PagedListOfRecipientEntry'];
export type PagedListOfSchemaRelationshipItem = components['schemas']['PagedListOfSchemaRelationshipItem'];
export type PagedListOfSecurityAuditEventItem = components['schemas']['PagedListOfSecurityAuditEventItem'];
export type PagedListOfSubscriptionEntry = components['schemas']['PagedListOfSubscriptionEntry'];
export type PagedListOfTaskEntry = components['schemas']['PagedListOfTaskEntry'];
export type PagedListOfUploadedDocumentItem = components['schemas']['PagedListOfUploadedDocumentItem'];
export type PagedListOfUserEntry = components['schemas']['PagedListOfUserEntry'];
export type ParameterValue = components['schemas']['ParameterValue'];
export type PauseAiActorResult = components['schemas']['PauseAiActorResult'];
export type PendingPlanSummary = components['schemas']['PendingPlanSummary'];
export type PreviewSchemaRelationshipDiscoveryResult = components['schemas']['PreviewSchemaRelationshipDiscoveryResult'];
export type ProblemTableEntry = components['schemas']['ProblemTableEntry'];
export type ProjectDataSourceEntry = components['schemas']['ProjectDataSourceEntry'];
export type ProjectDetailEntry = components['schemas']['ProjectDetailEntry'];
export type ProjectDocSectionEntry = components['schemas']['ProjectDocSectionEntry'];
export type ProjectDocumentationDetailEntry = components['schemas']['ProjectDocumentationDetailEntry'];
export type ProjectDocumentationHistoryEntry = components['schemas']['ProjectDocumentationHistoryEntry'];
export type ProjectMemberEntry = components['schemas']['ProjectMemberEntry'];
export type ProjectRepositoryEntry = components['schemas']['ProjectRepositoryEntry'];
export type ProjectSummaryEntry = components['schemas']['ProjectSummaryEntry'];
export type PromoteSignalToGoldenBody = components['schemas']['PromoteSignalToGoldenBody'];
export type PromoteSignalToGoldenResult = components['schemas']['PromoteSignalToGoldenResult'];
export type ProposedAction = components['schemas']['ProposedAction'];
export type ProposedRelationshipItem = components['schemas']['ProposedRelationshipItem'];
export type PushDocumentBody = components['schemas']['PushDocumentBody'];
export type PushDocumentResult = components['schemas']['PushDocumentResult'];
export type QueryChangeHistoryItem = components['schemas']['QueryChangeHistoryItem'];
export type QueryData = components['schemas']['QueryData'];
export type QueryDetailsData = components['schemas']['QueryDetailsData'];
export type QueryDraft = components['schemas']['QueryDraft'];
export type QueryFeedbackItem = components['schemas']['QueryFeedbackItem'];
export type QueryFolderData = components['schemas']['QueryFolderData'];
export type QueryListItem = components['schemas']['QueryListItem'];
export type QueryParameterData = components['schemas']['QueryParameterData'];
export type QueryPreviewResult = components['schemas']['QueryPreviewResult'];
export type QueryPreviewStep = components['schemas']['QueryPreviewStep'];
export type QueryResultPage = components['schemas']['QueryResultPage'];
export type QueryStepData = components['schemas']['QueryStepData'];
export type QueryStepParameterData = components['schemas']['QueryStepParameterData'];
export type QueryStepParameterSnapshot = components['schemas']['QueryStepParameterSnapshot'];
export type QueryStepSnapshot = components['schemas']['QueryStepSnapshot'];
export type QueryVersionDetail = components['schemas']['QueryVersionDetail'];
export type QueryVersionDiff = components['schemas']['QueryVersionDiff'];
export type QueryVersionSummary = components['schemas']['QueryVersionSummary'];
export type QuestionAnswerBody = components['schemas']['QuestionAnswerBody'];
export type QuestionAnswerItem = components['schemas']['QuestionAnswerItem'];
export type QuestionAnswerSaved = components['schemas']['QuestionAnswerSaved'];
export type RecheckGroundingResult = components['schemas']['RecheckGroundingResult'];
export type RecipientDestinationView = components['schemas']['RecipientDestinationView'];
export type RecipientEntry = components['schemas']['RecipientEntry'];
export type RecipientHeaderView = components['schemas']['RecipientHeaderView'];
export type RecordQueryFeedbackBody = components['schemas']['RecordQueryFeedbackBody'];
export type RecordQueryFeedbackResult = components['schemas']['RecordQueryFeedbackResult'];
export type RefineAiActorBody = components['schemas']['RefineAiActorBody'];
export type RefineAiActorResult = components['schemas']['RefineAiActorResult'];
export type RejectAiActorPlanResult = components['schemas']['RejectAiActorPlanResult'];
export type RepositoryPartialScan = components['schemas']['RepositoryPartialScan'];
export type RequestPlanRevisionResult = components['schemas']['RequestPlanRevisionResult'];
export type ResolveTaskBody = components['schemas']['ResolveTaskBody'];
export type RestoreQueryVersionResponse = components['schemas']['RestoreQueryVersionResponse'];
export type ResumeAiActorResult = components['schemas']['ResumeAiActorResult'];
export type RevokeEmbedGrantResult = components['schemas']['RevokeEmbedGrantResult'];
export type RoleEntry = components['schemas']['RoleEntry'];
export type RunEvalBody = components['schemas']['RunEvalBody'];
export type RunEvalResult = components['schemas']['RunEvalResult'];
export type RunMcpToolCommand = components['schemas']['RunMcpToolCommand'];
export type RunMcpToolResult = components['schemas']['RunMcpToolResult'];
export type RunMigrationJobResult = components['schemas']['RunMigrationJobResult'];
export type ScanAllRepositoriesResult = components['schemas']['ScanAllRepositoriesResult'];
export type SchemaRelationshipItem = components['schemas']['SchemaRelationshipItem'];
export type SearchProjectMemberCandidatesResult = components['schemas']['SearchProjectMemberCandidatesResult'];
export type SecurityAuditEventItem = components['schemas']['SecurityAuditEventItem'];
export type SecurityAuditEventVerdict = components['schemas']['SecurityAuditEventVerdict'];
export type SetAiActorOwnerBody = components['schemas']['SetAiActorOwnerBody'];
export type SetDataContractOwnerBody = components['schemas']['SetDataContractOwnerBody'];
export type SetDataSourceEnabledBody = components['schemas']['SetDataSourceEnabledBody'];
export type SetDataSourceMigrationWritesBody = components['schemas']['SetDataSourceMigrationWritesBody'];
export type SetKnowledgeSourceAudienceBody = components['schemas']['SetKnowledgeSourceAudienceBody'];
export type SetKnowledgeSourceAudienceResult = components['schemas']['SetKnowledgeSourceAudienceResult'];
export type SetKnowledgeSourceEnabledBody = components['schemas']['SetKnowledgeSourceEnabledBody'];
export type SetKnowledgeSourceStateResult = components['schemas']['SetKnowledgeSourceStateResult'];
export type SetProjectAccessModeRequest = components['schemas']['SetProjectAccessModeRequest'];
export type SetProjectAccessModeResult = components['schemas']['SetProjectAccessModeResult'];
export type SetProjectMemberRequest = components['schemas']['SetProjectMemberRequest'];
export type SetProjectMemberResult = components['schemas']['SetProjectMemberResult'];
export type SetQueryMcpToolRequest = components['schemas']['SetQueryMcpToolRequest'];
export type SetQueryMcpToolResult = components['schemas']['SetQueryMcpToolResult'];
export type SetSubscriptionOwnerBody = components['schemas']['SetSubscriptionOwnerBody'];
export type SetSubscriptionSlaBody = components['schemas']['SetSubscriptionSlaBody'];
export type SetTaskPriorityBody = components['schemas']['SetTaskPriorityBody'];
export type SetUserRolesBody = components['schemas']['SetUserRolesBody'];
export type SharedSourceGuardrail = components['schemas']['SharedSourceGuardrail'];
export type SharedSourceGuardrailsEntry = components['schemas']['SharedSourceGuardrailsEntry'];
export type SharedSourceProjectEntry = components['schemas']['SharedSourceProjectEntry'];
export type SnoozeTaskBody = components['schemas']['SnoozeTaskBody'];
export type SsoConfigResponse = components['schemas']['SsoConfigResponse'];
export type StepDiff = components['schemas']['StepDiff'];
export type SubscriptionDetail = components['schemas']['SubscriptionDetail'];
export type SubscriptionDetailAnomalyConfig = components['schemas']['SubscriptionDetailAnomalyConfig'];
export type SubscriptionDetailParameter = components['schemas']['SubscriptionDetailParameter'];
export type SubscriptionDetailRecipient = components['schemas']['SubscriptionDetailRecipient'];
export type SubscriptionEntry = components['schemas']['SubscriptionEntry'];
export type SubscriptionListData = components['schemas']['SubscriptionListData'];
export type TableMetadataDto = components['schemas']['TableMetadataDto'];
export type TaskCommentItem = components['schemas']['TaskCommentItem'];
export type TaskCommentsResult = components['schemas']['TaskCommentsResult'];
export type TaskDetailResult = components['schemas']['TaskDetailResult'];
export type TaskEntry = components['schemas']['TaskEntry'];
export type TaskExecutionItem = components['schemas']['TaskExecutionItem'];
export type TaskExecutionsResult = components['schemas']['TaskExecutionsResult'];
export type TaskRelatedItem = components['schemas']['TaskRelatedItem'];
export type TaskRelatedResult = components['schemas']['TaskRelatedResult'];
export type TaskResultHistoryItem = components['schemas']['TaskResultHistoryItem'];
export type TaskResultHistoryResult = components['schemas']['TaskResultHistoryResult'];
export type TestDataSourceConnectionCommand = components['schemas']['TestDataSourceConnectionCommand'];
export type TestDataSourceConnectionResult = components['schemas']['TestDataSourceConnectionResult'];
export type TestKnowledgeSourceBody = components['schemas']['TestKnowledgeSourceBody'];
export type TestKnowledgeSourceResult = components['schemas']['TestKnowledgeSourceResult'];
export type TestLlmConnectionCommand = components['schemas']['TestLlmConnectionCommand'];
export type TestLlmConnectionResult = components['schemas']['TestLlmConnectionResult'];
export type TestWebsiteSourceBody = components['schemas']['TestWebsiteSourceBody'];
export type ToggleQueryLockRequest = components['schemas']['ToggleQueryLockRequest'];
export type ToggleQueryLockResult = components['schemas']['ToggleQueryLockResult'];
export type UnlinkProjectDataSourceResult = components['schemas']['UnlinkProjectDataSourceResult'];
export type UpdateAdminSettingsCommand = components['schemas']['UpdateAdminSettingsCommand'];
export type UpdateDataContractBody = components['schemas']['UpdateDataContractBody'];
export type UpdateDataSourceBody = components['schemas']['UpdateDataSourceBody'];
export type UpdateDocumentationSectionRequest = components['schemas']['UpdateDocumentationSectionRequest'];
export type UpdateGlossaryTermBody = components['schemas']['UpdateGlossaryTermBody'];
export type UpdateGoldenCaseBody = components['schemas']['UpdateGoldenCaseBody'];
export type UpdateKnowledgeSourceResult = components['schemas']['UpdateKnowledgeSourceResult'];
export type UpdateMcpCallerGrantsCommand = components['schemas']['UpdateMcpCallerGrantsCommand'];
export type UpdateMcpProjectSettingsBody = components['schemas']['UpdateMcpProjectSettingsBody'];
export type UpdateMcpSettingsBody = components['schemas']['UpdateMcpSettingsBody'];
export type UpdatePatternStatusBody = components['schemas']['UpdatePatternStatusBody'];
export type UpdatePushSourceBody = components['schemas']['UpdatePushSourceBody'];
export type UpdatePushSourceResult = components['schemas']['UpdatePushSourceResult'];
export type UpdateQueryFolderRequest = components['schemas']['UpdateQueryFolderRequest'];
export type UpdateQueryResult = components['schemas']['UpdateQueryResult'];
export type UpdateRecipientBody = components['schemas']['UpdateRecipientBody'];
export type UpdateRepositoryTokenRequest = components['schemas']['UpdateRepositoryTokenRequest'];
export type UpdateSchemaRelationshipBody = components['schemas']['UpdateSchemaRelationshipBody'];
export type UpdateSchemaRelationshipResult = components['schemas']['UpdateSchemaRelationshipResult'];
export type UpdateUserBody = components['schemas']['UpdateUserBody'];
export type UpdateWebsiteSourceResult = components['schemas']['UpdateWebsiteSourceResult'];
export type UploadedDocumentItem = components['schemas']['UploadedDocumentItem'];
export type UserEntry = components['schemas']['UserEntry'];
export type UserRoleEntry = components['schemas']['UserRoleEntry'];
export type UserSettingsView = components['schemas']['UserSettingsView'];
export type VerifySchemaRelationshipBody = components['schemas']['VerifySchemaRelationshipBody'];
export type VerifySecurityAuditCommand = components['schemas']['VerifySecurityAuditCommand'];
export type VerifySecurityAuditResult = components['schemas']['VerifySecurityAuditResult'];
export type WebsiteSourceBody = components['schemas']['WebsiteSourceBody'];
export type $defs = Record<string, never>;
export interface operations {
    IssueEmbedToken: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: {
            content: {
                "application/json": null | components["schemas"]["IssueEmbedTokenBody"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    RenderEmbedQuery: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    GetEmbedFrame: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                publicId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    Health: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    GetCurrentUser: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["CurrentUserResponse"];
                };
            };
        };
    };
    GetSsoConfig: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["SsoConfigResponse"];
                };
            };
        };
    };
    GetCurrentPermissions: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["CurrentPermissionsResponse"];
                };
            };
        };
    };
    IssueCsrfToken: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    GetQueryVersions: {
        parameters: {
            query?: {
                Page?: number;
                PageSize?: number;
                Sort?: string;
            };
            header?: never;
            path: {
                queryId: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["PagedListOfQueryVersionSummary"];
                };
            };
        };
    };
    CreateWebsiteSource: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                projectId: number;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["WebsiteSourceBody"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["CreateWebsiteSourceResult"];
                };
            };
        };
    };
    CreatePushSource: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                projectId: number;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["CreatePushSourceBody"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["CreatePushSourceResult"];
                };
            };
        };
    };
    UpdatePushSource: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["UpdatePushSourceBody"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["UpdatePushSourceResult"];
                };
            };
        };
    };
    ReportKnowledgeGap: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                projectId: number;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["KnowledgeGapBody"];
            };
        };
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    CreateUploadSource: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                projectId: number;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["CreateUploadSourceBody"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["CreateUploadSourceResult"];
                };
            };
        };
    };
    GetHomeTrends: {
        parameters: {
            query?: {
                days?: number;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["GetHomeTrendsResult"];
                };
            };
        };
    };
    GetHomeActivity: {
        parameters: {
            query?: {
                limit?: number;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["GetHomeActivityResult"];
                };
            };
        };
    };
    GetHomeMigrationSummary: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["GetHomeMigrationSummaryResult"];
                };
            };
        };
    };
    GetHomeTaskSummary: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["GetHomeTaskSummaryResult"];
                };
            };
        };
    };
    GetExecutionUptime: {
        parameters: {
            query?: {
                hours?: number;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["GetExecutionUptimeResult"];
                };
            };
        };
    };
    GetProjects: {
        parameters: {
            query?: {
                Search?: string;
                ForApiKey?: boolean;
                Page?: number;
                PageSize?: number;
                Sort?: string;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["PagedListOfProjectSummaryEntry"];
                };
            };
        };
    };
    CreateProject: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["CreateProjectCommand"];
            };
        };
        responses: {
            /** @description Created */
            201: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["CreateProjectResult"];
                };
            };
        };
    };
    GetProjectDetail: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["GetProjectDetailResult"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    UpdateRepositoryToken: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["UpdateRepositoryTokenRequest"];
            };
        };
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    GetProjectDocumentation: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["GetProjectDocumentationResult"];
                };
            };
        };
    };
    GetImportedDocuments: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["GetImportedDocumentsResult"];
                };
            };
        };
    };
    GetImportedDocument: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
                documentId: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["GetImportedDocumentResult"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    UpdateDocumentationSection: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["UpdateDocumentationSectionRequest"];
            };
        };
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    GenerateProjectDocumentation: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["GenerateProjectDocumentationResult"];
                };
            };
        };
    };
    StartProjectDocumentationGeneration: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description Accepted */
            202: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["BackgroundTaskTicket"];
                };
            };
        };
    };
    GetProjectDocumentationGeneration: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
                taskId: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["BackgroundTaskStatus"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    ExportProjectDocumentation: {
        parameters: {
            query: {
                asHtml: boolean;
            };
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    InstructDocumentation: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["InstructDocumentationRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["InstructDocumentationResult"];
                };
            };
        };
    };
    ScanAllRepositories: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["ScanAllRepositoriesResult"];
                };
            };
        };
    };
    StartRepositoryScan: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description Accepted */
            202: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["BackgroundTaskTicket"];
                };
            };
        };
    };
    GetRepositoryScan: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
                taskId: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["BackgroundTaskStatus"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    GetProjectMcpContext: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["GetProjectMcpContextResult"];
                };
            };
        };
    };
    LinkProjectDataSources: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["LinkProjectDataSourcesRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["LinkProjectDataSourcesResult"];
                };
            };
        };
    };
    UnlinkProjectDataSource: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
                dataSourceId: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["UnlinkProjectDataSourceResult"];
                };
            };
        };
    };
    GetProjectMembers: {
        parameters: {
            query?: {
                Page?: number;
                PageSize?: number;
                Sort?: string;
            };
            header?: never;
            path: {
                projectId: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["PagedListOfProjectMemberEntry"];
                };
            };
        };
    };
    SearchProjectMemberCandidates: {
        parameters: {
            query?: {
                search?: string;
            };
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["SearchProjectMemberCandidatesResult"];
                };
            };
        };
    };
    SetProjectMember: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
                userId: number;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["SetProjectMemberRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["SetProjectMemberResult"];
                };
            };
        };
    };
    RemoveProjectMember: {
        parameters: {
            query?: {
                force?: boolean;
            };
            header?: never;
            path: {
                id: number;
                userId: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    SetProjectAccessMode: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["SetProjectAccessModeRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["SetProjectAccessModeResult"];
                };
            };
        };
    };
    GetQueryFolders: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["GetQueryFoldersResult"];
                };
            };
        };
    };
    CreateQueryFolder: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["CreateQueryFolderCommand"];
            };
        };
        responses: {
            /** @description Created */
            201: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["CreateQueryFolderResult"];
                };
            };
        };
    };
    ListQueryFolders: {
        parameters: {
            query?: {
                Search?: string;
                FolderId?: number;
                Page?: number;
                PageSize?: number;
                Sort?: string;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["PagedListOfQueryFolderData"];
                };
            };
        };
    };
    UpdateQueryFolder: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["UpdateQueryFolderRequest"];
            };
        };
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    DeleteQueryFolder: {
        parameters: {
            query?: {
                moveQueriesToParent?: boolean;
            };
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    MoveQueryToFolder: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["MoveQueryToFolderRequest"];
            };
        };
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    GetQueries: {
        parameters: {
            query?: {
                QueryId?: number;
                DataSourceId?: number;
                QueryName?: string;
                FolderId?: number;
                SearchTerm?: string;
                Page?: number;
                PageSize?: number;
                Sort?: string;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["PagedListOfQueryListItem"];
                };
            };
        };
    };
    CreateQuery: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["CreateQueryBody"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["CreateQueryResult"];
                };
            };
        };
    };
    GetQueryDetail: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["QueryDetailsData"];
                };
            };
        };
    };
    UpdateQuery: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["QueryData"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["UpdateQueryResult"];
                };
            };
        };
    };
    ToggleQueryLock: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["ToggleQueryLockRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["ToggleQueryLockResult"];
                };
            };
        };
    };
    GetQueryChangeHistory: {
        parameters: {
            query?: {
                StepId?: number;
                ChangeSource?: components["schemas"]["ChangeSource"];
                FromDate?: string;
                ToDate?: string;
                Page?: number;
                PageSize?: number;
                Sort?: string;
            };
            header?: never;
            path: {
                queryId: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["PagedListOfQueryChangeHistoryItem"];
                };
            };
        };
    };
    SetQueryMcpTool: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["SetQueryMcpToolRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["SetQueryMcpToolResult"];
                };
            };
        };
    };
    ExecuteQueryPreview: {
        parameters: {
            query?: {
                Page?: number;
                PageSize?: number;
                Sort?: string;
            };
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: {
            content: {
                "application/json": null | components["schemas"]["ExecuteQueryPreviewRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["QueryPreviewResult"];
                };
            };
        };
    };
    ExecuteStepPreview: {
        parameters: {
            query?: {
                Page?: number;
                PageSize?: number;
                Sort?: string;
            };
            header?: never;
            path: {
                id: number;
                stepOrder: number;
            };
            cookie?: never;
        };
        requestBody?: {
            content: {
                "application/json": null | components["schemas"]["ExecuteStepPreviewRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["QueryPreviewResult"];
                };
            };
        };
    };
    GetQueryVersionDetail: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["QueryVersionDetail"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    DiffQueryVersions: {
        parameters: {
            query: {
                versionIdA: number;
                versionIdB: number;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["QueryVersionDiff"];
                };
            };
        };
    };
    RestoreQueryVersion: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["RestoreQueryVersionResponse"];
                };
            };
        };
    };
    GetPendingApprovals: {
        parameters: {
            query?: {
                QueryId?: number;
                Page?: number;
                PageSize?: number;
                Sort?: string;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["PagedListOfApprovalRequestSummary"];
                };
            };
        };
    };
    GetApprovalDetail: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["ApprovalRequestDetail"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    ApproveQueryChange: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["ApproveRejectRequest"];
            };
        };
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    RejectQueryChange: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["ApproveRejectRequest"];
            };
        };
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    GetChangeApprovals: {
        parameters: {
            query?: {
                Kind?: components["schemas"]["ChangeApprovalKind"];
                Page?: number;
                PageSize?: number;
                Sort?: string;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["PagedListOfChangeApprovalSummary"];
                };
            };
        };
    };
    GetChangeApprovalDetail: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["ChangeApprovalDetail"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    ApproveChange: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["ChangeDecisionRequest"];
            };
        };
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    RejectChange: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["ChangeDecisionRequest"];
            };
        };
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    GetApiKeys: {
        parameters: {
            query?: {
                Page?: number;
                PageSize?: number;
                Sort?: string;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["PagedListOfApiKeyEntry"];
                };
            };
        };
    };
    CreateApiKey: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["CreateApiKeyCommand"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["CreateApiKeyResult"];
                };
            };
        };
    };
    RevokeApiKey: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    GetAllApiKeys: {
        parameters: {
            query?: {
                UserId?: number;
                Page?: number;
                PageSize?: number;
                Sort?: string;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["PagedListOfAdminApiKeyEntry"];
                };
            };
        };
    };
    AdminRevokeApiKey: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    GetDataQualityOverview: {
        parameters: {
            query?: {
                dataSourceId?: number;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["DataQualityOverviewData"][];
                };
            };
        };
    };
    ListDataQualityOverview: {
        parameters: {
            query?: {
                DataSourceId?: number;
                Page?: number;
                PageSize?: number;
                Sort?: string;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["PagedListOfDataQualityOverviewData"];
                };
            };
        };
    };
    GetDataContracts: {
        parameters: {
            query?: {
                DataSourceId?: number;
                Page?: number;
                PageSize?: number;
                Sort?: string;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["PagedListOfDataContractData"];
                };
            };
        };
    };
    CreateDataContract: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["CreateDataContractCommand"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["CreateDataContractResult"];
                };
            };
        };
    };
    GetDataContractDetail: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["DataContractData"];
                };
            };
        };
    };
    UpdateDataContract: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["UpdateDataContractBody"];
            };
        };
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    DeleteDataContract: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    SetDataContractOwner: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["SetDataContractOwnerBody"];
            };
        };
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    GetEvaluationHistory: {
        parameters: {
            query?: {
                take?: number;
            };
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["GetEvaluationHistoryResult"];
                };
            };
        };
    };
    EvaluateDataContract: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["DataQualityEvaluationData"];
                };
            };
        };
    };
    GetMcpSettings: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["GetMcpSettingsResult"];
                };
            };
        };
    };
    UpdateMcpSettings: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["UpdateMcpSettingsBody"];
            };
        };
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    GetMcpDeploymentLocks: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["GetMcpDeploymentLocksResult"];
                };
            };
        };
    };
    GetMcpCallerConfiguration: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["GetMcpCallerConfigurationResult"];
                };
            };
        };
    };
    GetMcpCallerGrants: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["GetMcpCallerGrantsResult"];
                };
            };
        };
    };
    UpdateMcpCallerGrants: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["UpdateMcpCallerGrantsCommand"];
            };
        };
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    GetHostTools: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["GetHostToolsResult"];
                };
            };
        };
    };
    GetMcpProjectSettings: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                projectId: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["GetMcpProjectSettingsResult"];
                };
            };
        };
    };
    UpdateMcpProjectSettings: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                projectId: number;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["UpdateMcpProjectSettingsBody"];
            };
        };
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    GetLearnedPatterns: {
        parameters: {
            query?: {
                ProjectId?: number;
                DataSourceId?: number;
                Status?: components["schemas"]["McpPatternStatus"];
                PatternType?: components["schemas"]["McpPatternType"];
                TableName?: string;
                Page?: number;
                PageSize?: number;
                Sort?: string;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["PagedListOfLearnedPatternEntry"];
                };
            };
        };
    };
    UpdatePatternStatus: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["UpdatePatternStatusBody"];
            };
        };
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    GetDocumentationPatches: {
        parameters: {
            query?: {
                ProjectId?: number;
                Status?: components["schemas"]["McpDocPatchStatus"];
                Page?: number;
                PageSize?: number;
                Sort?: string;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["PagedListOfDocumentationPatchEntry"];
                };
            };
        };
    };
    ApplyDocumentationPatch: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    RejectDocumentationPatch: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    GetMcpTools: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["GetMcpToolsResult"];
                };
            };
        };
    };
    GetMcpOverview: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["McpOverviewResult"];
                };
            };
        };
    };
    GetMcpOverviewSavedQueries: {
        parameters: {
            query?: {
                ProjectId?: number;
                Page?: number;
                PageSize?: number;
                Sort?: string;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["PagedListOfMcpOverviewSavedQuery"];
                };
            };
        };
    };
    RunMcpTool: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["RunMcpToolCommand"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["RunMcpToolResult"];
                };
            };
        };
    };
    GetLearningStats: {
        parameters: {
            query?: {
                projectId?: number;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["LearningStatsResult"];
                };
            };
        };
    };
    GetMcpAuditLogs: {
        parameters: {
            query: {
                from: string;
                to: string;
                projectId?: number;
                tool?: string;
                callerHash?: string;
                userId?: number;
                page?: number;
                pageSize?: number;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["GetMcpAuditLogsResult"];
                };
            };
        };
    };
    PromoteSignalToGolden: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["PromoteSignalToGoldenBody"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["PromoteSignalToGoldenResult"];
                };
            };
        };
    };
    GetQueryFeedback: {
        parameters: {
            query?: {
                ProjectId?: number;
                Verdict?: components["schemas"]["McpUserVerdict"];
                Page?: number;
                PageSize?: number;
                Sort?: string;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["PagedListOfQueryFeedbackItem"];
                };
            };
        };
    };
    RecordQueryFeedback: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["RecordQueryFeedbackBody"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["RecordQueryFeedbackResult"];
                };
            };
        };
    };
    GetGoldenCases: {
        parameters: {
            query?: {
                projectId?: number;
                dataSourceId?: number;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["GoldenCaseItem"][];
                };
            };
        };
    };
    ListGoldenCases: {
        parameters: {
            query?: {
                Id?: number;
                ProjectId?: number;
                DataSourceId?: number;
                Page?: number;
                PageSize?: number;
                Sort?: string;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["PagedListOfGoldenCaseItem"];
                };
            };
        };
    };
    GetGoldenCandidates: {
        parameters: {
            query?: {
                ProjectId?: number;
                Page?: number;
                PageSize?: number;
                Sort?: string;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["PagedListOfGoldenCandidateItem"];
                };
            };
        };
    };
    RecheckGrounding: {
        parameters: {
            query: {
                projectId: number;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["RecheckGroundingResult"];
                };
            };
        };
    };
    UpdateGoldenCase: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["UpdateGoldenCaseBody"];
            };
        };
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    GetEvalRuns: {
        parameters: {
            query?: {
                projectId?: number;
                take?: number;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["EvalRunListItem"][];
                };
            };
        };
    };
    RunEval: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["RunEvalBody"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["RunEvalResult"];
                };
            };
        };
    };
    GetEvalResults: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                runId: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["EvalResultItem"][];
                };
            };
        };
    };
    ListEvalResults: {
        parameters: {
            query?: {
                Page?: number;
                PageSize?: number;
                Sort?: string;
            };
            header?: never;
            path: {
                runId: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["PagedListOfEvalResultItem"];
                };
            };
        };
    };
    GetGlossaryTerms: {
        parameters: {
            query: {
                projectId: number;
                dataSourceId?: number;
                includeInactive: boolean;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["GlossaryTermItem"][];
                };
            };
        };
    };
    CreateGlossaryTerm: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["CreateGlossaryTermBody"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["CreateGlossaryTermResult"];
                };
            };
        };
    };
    UpdateGlossaryTerm: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["UpdateGlossaryTermBody"];
            };
        };
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    DeleteGlossaryTerm: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    ListGlossaryTerms: {
        parameters: {
            query: {
                ProjectId: number;
                DataSourceId?: number;
                IncludeInactive?: boolean;
                Search?: string;
                Page?: number;
                PageSize?: number;
                Sort?: string;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["PagedListOfGlossaryTermItem"];
                };
            };
        };
    };
    GetAiActorList: {
        parameters: {
            query?: {
                DataSourceId?: number;
                IncludeArchived?: boolean;
                Page?: number;
                PageSize?: number;
                Sort?: string;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["PagedListOfAiActorListItem"];
                };
            };
        };
    };
    CreateAiActor: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["CreateAiActorCommand"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["CreateAiActorResult"];
                };
            };
        };
    };
    GetAiActorDetails: {
        parameters: {
            query?: {
                executionHistoryLimit?: number;
            };
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["GetAiActorDetailsResult"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    ArchiveAiActor: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["ArchiveAiActorResult"];
                };
            };
        };
    };
    ExecuteAiActorThinkCycle: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["ExecuteAiActorThinkCycleResult"];
                };
            };
        };
    };
    StartAiActorThink: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description Accepted */
            202: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["BackgroundTaskTicket"];
                };
            };
        };
    };
    GetAiActorThinkTask: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
                taskId: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["BackgroundTaskStatus"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    PauseAiActor: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["PauseAiActorResult"];
                };
            };
        };
    };
    ResumeAiActor: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["ResumeAiActorResult"];
                };
            };
        };
    };
    RefineAiActor: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["RefineAiActorBody"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["RefineAiActorResult"];
                };
            };
        };
    };
    SetAiActorOwner: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["SetAiActorOwnerBody"];
            };
        };
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    GetPendingPlans: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["GetPendingPlansResult"];
                };
            };
        };
    };
    GetPendingPlanCount: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["GetPendingPlanCountResult"];
                };
            };
        };
    };
    GetAiActorPlan: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["GetAiActorPlanResult"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    ApproveAiActorPlan: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["AiActorPlanDecisionBody"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["ApproveAiActorPlanResult"];
                };
            };
        };
    };
    RejectAiActorPlan: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["AiActorPlanRejectBody"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["RejectAiActorPlanResult"];
                };
            };
        };
    };
    RequestPlanRevision: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["AiActorPlanRevisionBody"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["RequestPlanRevisionResult"];
                };
            };
        };
    };
    GetNotifications: {
        parameters: {
            query?: {
                Status?: components["schemas"]["NotificationStatus"];
                SubscriptionId?: number;
                Page?: number;
                PageSize?: number;
                Sort?: string;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["PagedListOfNotificationEntry"];
                };
            };
        };
    };
    GetNotificationDetail: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["GetNotificationDetailResult"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    GetControlTowerStatistics: {
        parameters: {
            query?: {
                dataSourceId?: number;
                folderId?: number;
                healthStatus?: components["schemas"]["HealthStatus"];
                hasUnresolvedTasks?: boolean;
                searchKeyword?: string;
                timeRangeDays?: number;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["GetControlTowerStatisticsResult"];
                };
            };
        };
    };
    GetControlTowerHealth: {
        parameters: {
            query?: {
                DataSourceId?: number;
                FolderId?: number;
                HealthStatus?: components["schemas"]["HealthStatus"];
                HasUnresolvedTasks?: boolean;
                SearchKeyword?: string;
                TimeRangeDays?: number;
                Page?: number;
                PageSize?: number;
                Sort?: string;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["PagedListOfControlTowerSubscriptionHealthData"];
                };
            };
        };
    };
    GetControlTowerSubscriptionDetail: {
        parameters: {
            query?: {
                timeRangeDays?: number;
            };
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["GetControlTowerSubscriptionDetailResult"];
                };
            };
        };
    };
    GetMigrationJobs: {
        parameters: {
            query?: {
                Search?: string;
                Page?: number;
                PageSize?: number;
                Sort?: string;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["PagedListOfMigrationJobListItem"];
                };
            };
        };
    };
    CreateMigrationJob: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["CreateMigrationJobCommand"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["CreateMigrationJobResult"];
                };
            };
        };
    };
    GetMigrationJob: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["MigrationJobListItem"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    DeleteMigrationJob: {
        parameters: {
            query?: {
                forceDelete?: boolean;
            };
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["DeleteMigrationJobResult"];
                };
            };
        };
    };
    RunMigrationJob: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["RunMigrationJobResult"];
                };
            };
        };
    };
    StartMigrationJobRun: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description Accepted */
            202: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["BackgroundTaskTicket"];
                };
            };
        };
    };
    GetMigrationJobRun: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
                taskId: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["BackgroundTaskStatus"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    GetMigrationExecutions: {
        parameters: {
            query?: {
                MigrationJobId?: number;
                Status?: components["schemas"]["MigrationStatus"];
                StartDate?: string;
                EndDate?: string;
                Page?: number;
                PageSize?: number;
                Sort?: string;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["PagedListOfMigrationExecutionDto"];
                };
            };
        };
    };
    ListEmbedGrants: {
        parameters: {
            query?: {
                ProjectId?: number;
                Page?: number;
                PageSize?: number;
                Sort?: string;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["PagedListOfEmbedGrantListItem"];
                };
            };
        };
    };
    CreateEmbedGrant: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["CreateEmbedGrantBody"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["CreateEmbedGrantResult"];
                };
            };
        };
    };
    RevokeEmbedGrant: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["RevokeEmbedGrantResult"];
                };
            };
        };
    };
    GetKnowledgeSources: {
        parameters: {
            query?: {
                Page?: number;
                PageSize?: number;
                Sort?: string;
            };
            header?: never;
            path: {
                projectId: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["PagedListOfKnowledgeSourceItem"];
                };
            };
        };
    };
    CreateKnowledgeSource: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                projectId: number;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["KnowledgeSourceBody"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["CreateKnowledgeSourceResult"];
                };
            };
        };
    };
    SetKnowledgeSourceState: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["SetKnowledgeSourceEnabledBody"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["SetKnowledgeSourceStateResult"];
                };
            };
        };
    };
    SetKnowledgeSourceAudience: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["SetKnowledgeSourceAudienceBody"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["SetKnowledgeSourceAudienceResult"];
                };
            };
        };
    };
    UpdateKnowledgeSource: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["KnowledgeSourceBody"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["UpdateKnowledgeSourceResult"];
                };
            };
        };
    };
    RemoveKnowledgeSource: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    TestKnowledgeSource: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["TestKnowledgeSourceBody"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["TestKnowledgeSourceResult"];
                };
            };
        };
    };
    StartKnowledgeSourceSync: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description Accepted */
            202: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["BackgroundTaskTicket"];
                };
            };
        };
    };
    GetKnowledgeSourceSync: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
                taskId: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["BackgroundTaskStatus"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    UpdateWebsiteSource: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["WebsiteSourceBody"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["UpdateWebsiteSourceResult"];
                };
            };
        };
    };
    TestWebsiteSource: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["TestWebsiteSourceBody"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["TestKnowledgeSourceResult"];
                };
            };
        };
    };
    PushDocument: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                projectId: number;
                sourceKey: string;
                path: string;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["PushDocumentBody"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["PushDocumentResult"];
                };
            };
        };
    };
    ArchivePushedDocument: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                projectId: number;
                sourceKey: string;
                path: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    GetQuestionAnswers: {
        parameters: {
            query?: {
                Search?: string;
                Page?: number;
                PageSize?: number;
                Sort?: string;
            };
            header?: never;
            path: {
                projectId: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["PagedListOfQuestionAnswerItem"];
                };
            };
        };
    };
    CreateQuestionAnswer: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                projectId: number;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["QuestionAnswerBody"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["QuestionAnswerSaved"];
                };
            };
        };
    };
    UpdateQuestionAnswer: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                projectId: number;
                documentId: number;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["QuestionAnswerBody"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["QuestionAnswerSaved"];
                };
            };
        };
    };
    DeleteQuestionAnswer: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                projectId: number;
                documentId: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    GetKnowledgeSuggestions: {
        parameters: {
            query?: {
                Kind?: components["schemas"]["KnowledgeSuggestionKind"];
                Page?: number;
                PageSize?: number;
                Sort?: string;
            };
            header?: never;
            path: {
                projectId: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["PagedListOfKnowledgeSuggestionItem"];
                };
            };
        };
    };
    SuggestQuestionAnswer: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                projectId: number;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["QuestionAnswerBody"];
            };
        };
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    UpdateKnowledgeSuggestion: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                projectId: number;
                suggestionId: number;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["KnowledgeSuggestionBody"];
            };
        };
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    DismissKnowledgeSuggestion: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                projectId: number;
                suggestionId: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    AcceptKnowledgeSuggestion: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                projectId: number;
                suggestionId: number;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["QuestionAnswerBody"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["QuestionAnswerSaved"];
                };
            };
        };
    };
    UploadDocument: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "multipart/form-data": components["schemas"]["DocumentUploadForm"];
            };
        };
        responses: {
            /** @description Accepted */
            202: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["BackgroundTaskTicket"];
                };
            };
        };
    };
    GetDocumentUpload: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
                taskId: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["BackgroundTaskStatus"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    GetUploadedDocuments: {
        parameters: {
            query?: {
                Page?: number;
                PageSize?: number;
                Sort?: string;
            };
            header?: never;
            path: {
                knowledgeSourceId: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["PagedListOfUploadedDocumentItem"];
                };
            };
        };
    };
    DeleteUploadedDocument: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
                documentId: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    GetRecipients: {
        parameters: {
            query?: {
                Search?: string;
                Page?: number;
                PageSize?: number;
                Sort?: string;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["PagedListOfRecipientEntry"];
                };
            };
        };
    };
    CreateRecipient: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["CreateRecipientCommand"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["CreateRecipientResult"];
                };
            };
        };
    };
    UpdateRecipient: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["UpdateRecipientBody"];
            };
        };
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    DeleteRecipient: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    GetSubscriptions: {
        parameters: {
            query: {
                Search?: string;
                Archived: boolean;
                Page?: number;
                PageSize?: number;
                Sort?: string;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["PagedListOfSubscriptionEntry"];
                };
            };
        };
    };
    CreateSubscription: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["CreateSubscriptionCommand"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["CreateSubscriptionResult"];
                };
            };
        };
    };
    GetSubscriptionDetail: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["GetSubscriptionDetailResult"];
                };
            };
        };
    };
    DeleteSubscription: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    ReactivateSubscription: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    SetSubscriptionSla: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["SetSubscriptionSlaBody"];
            };
        };
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    TestSubscription: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    AddSubscriptionRecipients: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["AddSubscriptionRecipientsBody"];
            };
        };
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    RemoveSubscriptionRecipient: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
                recipientId: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    GetSubscriptionAnomalyChart: {
        parameters: {
            query?: {
                days?: number;
            };
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["GetSubscriptionAnomalyChartResult"];
                };
            };
        };
    };
    SetSubscriptionOwner: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["SetSubscriptionOwnerBody"];
            };
        };
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    GetDataSources: {
        parameters: {
            query?: {
                Search?: string;
                DatabaseOnly?: boolean;
                MigrationTargets?: boolean;
                Page?: number;
                PageSize?: number;
                Sort?: string;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["PagedListOfDataSourceEntry"];
                };
            };
        };
    };
    CreateDataSource: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["CreateDataSourceCommand"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["CreateDataSourceResult"];
                };
            };
        };
    };
    GetDataSource: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["DataSourceEntry"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    UpdateDataSource: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["UpdateDataSourceBody"];
            };
        };
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    DeleteDataSource: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    TestDataSourceConnection: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["TestDataSourceConnectionCommand"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["TestDataSourceConnectionResult"];
                };
            };
        };
    };
    GetDataSourceMetadata: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["DatabaseMetadataSnapshot"];
                };
            };
        };
    };
    RefreshDataSourceMetadata: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["DatabaseMetadataSnapshot"];
                };
            };
        };
    };
    StartDataSourceMetadataRefresh: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description Accepted */
            202: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["BackgroundTaskTicket"];
                };
            };
        };
    };
    GetDataSourceMetadataRefresh: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
                taskId: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["BackgroundTaskStatus"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    GetDescriptionItems: {
        parameters: {
            query?: {
                Page?: number;
                PageSize?: number;
                Sort?: string;
            };
            header?: never;
            path: {
                dataSourceId: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["PagedListOfDescriptionItem"];
                };
            };
        };
    };
    DescribeTableColumns: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                dataSourceId: number;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["DescribeTableColumnsBody"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["DescribeTableColumnsResult"];
                };
            };
        };
    };
    SetDataSourceEnabled: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["SetDataSourceEnabledBody"];
            };
        };
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    SetDataSourceMigrationWrites: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["SetDataSourceMigrationWritesBody"];
            };
        };
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    GetSchemaRelationships: {
        parameters: {
            query?: {
                Origin?: components["schemas"]["SchemaRelationshipOrigin"];
                VerifiedOnly?: boolean;
                Page?: number;
                PageSize?: number;
                Sort?: string;
            };
            header?: never;
            path: {
                dataSourceId: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["PagedListOfSchemaRelationshipItem"];
                };
            };
        };
    };
    CreateSchemaRelationship: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                dataSourceId: number;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["CreateSchemaRelationshipBody"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["CreateSchemaRelationshipResult"];
                };
            };
        };
    };
    UpdateSchemaRelationship: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                dataSourceId: number;
                relationshipId: number;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["UpdateSchemaRelationshipBody"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["UpdateSchemaRelationshipResult"];
                };
            };
        };
    };
    DeleteSchemaRelationship: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                dataSourceId: number;
                relationshipId: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    VerifySchemaRelationship: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                dataSourceId: number;
                relationshipId: number;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["VerifySchemaRelationshipBody"];
            };
        };
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    PreviewSchemaRelationshipDiscovery: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                dataSourceId: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["PreviewSchemaRelationshipDiscoveryResult"];
                };
            };
        };
    };
    GetSchemaHealth: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                dataSourceId: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["GetSchemaHealthResult"];
                };
            };
        };
    };
    GetAdminSettings: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["GetAdminSettingsResult"];
                };
            };
        };
    };
    UpdateAdminSettings: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["UpdateAdminSettingsCommand"];
            };
        };
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    GetLlmProviders: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["GetLlmProvidersResult"];
                };
            };
        };
    };
    TestLlmConnection: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["TestLlmConnectionCommand"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["TestLlmConnectionResult"];
                };
            };
        };
    };
    GetUserSettings: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["GetUserSettingsResult"];
                };
            };
        };
    };
    ChangeOwnPassword: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["ChangeOwnPasswordCommand"];
            };
        };
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    GetTasks: {
        parameters: {
            query?: {
                SubscriptionId?: number;
                Resolved?: boolean;
                Page?: number;
                PageSize?: number;
                Sort?: string;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["PagedListOfTaskEntry"];
                };
            };
        };
    };
    GetTaskDetail: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["TaskDetailResult"];
                };
            };
            /** @description Not Found */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    ResolveTask: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["ResolveTaskBody"];
            };
        };
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    GetTaskExecutions: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["TaskExecutionsResult"];
                };
            };
        };
    };
    GetTaskRelated: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["TaskRelatedResult"];
                };
            };
        };
    };
    GetTaskResultHistory: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["TaskResultHistoryResult"];
                };
            };
        };
    };
    GetTaskComments: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["TaskCommentsResult"];
                };
            };
        };
    };
    AddTaskComment: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["AddTaskCommentBody"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["AddTaskCommentResult"];
                };
            };
        };
    };
    AssignTask: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["AssignTaskBody"];
            };
        };
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    SnoozeTask: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["SnoozeTaskBody"];
            };
        };
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    SetTaskPriority: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["SetTaskPriorityBody"];
            };
        };
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    WatchTask: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    UnwatchTask: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    GetUsers: {
        parameters: {
            query?: {
                Search?: string;
                Page?: number;
                PageSize?: number;
                Sort?: string;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["PagedListOfUserEntry"];
                };
            };
        };
    };
    GetRoles: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["GetRolesResult"];
                };
            };
        };
    };
    CreateInternalUser: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["CreateInternalUserCommand"];
            };
        };
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    CreateExternalUser: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["CreateExternalUserCommand"];
            };
        };
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    UpdateUser: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["UpdateUserBody"];
            };
        };
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    ToggleUserEnabled: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    SetUserRoles: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["SetUserRolesBody"];
            };
        };
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    GetUserOwnedResources: {
        parameters: {
            query: {
                Kind: components["schemas"]["OwnedResourceKind"];
                Page?: number;
                PageSize?: number;
                Sort?: string;
            };
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["PagedListOfOwnedResourceItem"];
                };
            };
        };
    };
    SignUserOutEverywhere: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                id: number;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description No Content */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    GetSecurityAuditEvents: {
        parameters: {
            query?: {
                From?: string;
                To?: string;
                Category?: string;
                Action?: string;
                ActorUserId?: number;
                ResourceType?: string;
                ResourceId?: string;
                ProjectId?: number;
                Page?: number;
                PageSize?: number;
                Sort?: string;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["PagedListOfSecurityAuditEventItem"];
                };
            };
        };
    };
    VerifySecurityAudit: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["VerifySecurityAuditCommand"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["VerifySecurityAuditResult"];
                };
            };
        };
    };
    GetExecutionLog: {
        parameters: {
            query?: {
                From?: string;
                To?: string;
                DataSourceId?: number;
                TriggeredByUserId?: number;
                Status?: components["schemas"]["QueryExecutionLogStatus"];
                ExecutionContext?: string;
                Page?: number;
                PageSize?: number;
                Sort?: string;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["PagedListOfExecutionLogEntry"];
                };
            };
        };
    };
    ExportExecutionLog: {
        parameters: {
            query?: {
                From?: string;
                To?: string;
                DataSourceId?: number;
                TriggeredByUserId?: number;
                Status?: components["schemas"]["QueryExecutionLogStatus"];
                ExecutionContext?: string;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
    CreateSuperAdmin: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["CreateSuperAdminRequest"];
            };
        };
        responses: {
            /** @description OK */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
        };
    };
}
export enum AiActorActionType {
    CreateQuery = 1,
    CreateSubscription = 2,
    RefineQuery = 3,
    ArchiveQuery = 4,
    ArchiveSubscription = 5,
    SendNotification = 6
}
export enum AiActorExecutionPhase {
    Analyzing = 1,
    Planning = 2,
    Executing = 3,
    Notifying = 4,
    Completed = 5,
    Failed = 6,
    Skipped = 7
}
export enum AiActorPlanStatus {
    PendingApproval = 1,
    Executing = 2,
    Executed = 3,
    Rejected = 4,
    Expired = 5,
    RevisionRequested = 6
}
export enum AiActorStatus {
    Draft = 1,
    Active = 2,
    Paused = 3,
    Failed = 4,
    Archived = 5
}
export enum AiProvider {
    OpenAI = 0,
    Claude = 1,
    AzureOpenAI = 2,
    Bedrock = 3
}
export enum AnomalyDetectionMethod {
    StandardDeviation = 1,
    IQR = 2,
    PercentageChange = 3
}
export enum AnomalySensitivity {
    Low = 1,
    Medium = 2,
    High = 3
}
export enum ApprovalStatus {
    Pending = 1,
    Approved = 2,
    Rejected = 3,
    Superseded = 4
}
export enum BackgroundTaskState {
    Queued = 0,
    Running = 1,
    Succeeded = 2,
    Failed = 3,
    Skipped = 4
}
export enum BedrockAuthMode {
    IamRole = 0,
    AccessKey = 1,
    TemporaryCredentials = 2
}
export enum ChangeApprovalKind {
    MigrationJob = 1,
    CustomSqlRules = 2,
    RecipientDestination = 3,
    DataSourceConnection = 4,
    LlmConnection = 5,
    AdminRoleGrant = 6
}
export enum ChangeSource {
    User = 1,
    AiActor = 2,
    Import = 3
}
export enum DatabaseEngineType {
    PostgreSQL = 1,
    MSSQL = 2,
    MySQL = 3,
    SQLite = 4,
    AzureSynapse = 5,
    Snowflake = 6
}
export enum DataContractRuleType {
    Freshness = 1,
    Volume = 2,
    NullRate = 3,
    Uniqueness = 4,
    Referential = 5,
    Range = 6,
    Pattern = 7,
    CustomSql = 8
}
export enum DataContractSeverity {
    Critical = 1,
    High = 2,
    Medium = 3,
    Low = 4
}
export enum DataQualityTrendDirection {
    Improving = 1,
    Stable = 2,
    Degrading = 3
}
export enum DataSourceType {
    Database = 1,
    CloudWatch = 2,
    Prometheus = 3,
    Datadog = 4,
    ElasticSearch = 5,
    Databricks = 6,
    BigQuery = 7,
    Api = 8
}
export enum DocumentAudience {
    Project = 0,
    SignedIn = 1,
    Public = 2
}
export enum DocumentIndexingState {
    KeywordOnly = 0,
    Pending = 1,
    Indexed = 2
}
export enum FileType {
    Csv = 1,
    Xlsx = 2
}
export enum GroundingRecheckKind {
    GoldenCase = 0,
    LearnedPattern = 1
}
export enum HealthStatus {
    Green = 1,
    Amber = 2,
    Red = 3,
    Stalled = 4
}
export enum KnowledgeSourceType {
    Confluence = 1,
    Push = 2,
    QuestionAnswers = 3,
    Upload = 4,
    Website = 5
}
export enum KnowledgeSuggestionKind {
    Gap = 1,
    Pair = 2
}
export enum McpDescriptionSource {
    Curated = 1,
    Generated = 2
}
export enum McpDocPatchStatus {
    Proposed = 0,
    Applied = 1,
    Rejected = 2
}
export enum McpDocPatchTarget {
    ColumnDescription = 0,
    TableDescription = 1,
    DocumentationSection = 2
}
export enum McpEvalFailureTag {
    None = 0,
    RetrievalFailure = 1,
    SqlReasoningFailure = 2,
    ExecutionError = 3,
    HarnessError = 4
}
export enum McpEvalRunTrigger {
    Manual = 0,
    Scheduled = 1
}
export enum McpFeedbackReason {
    WrongTable = 1,
    WrongColumn = 2,
    WrongJoin = 3,
    WrongFilter = 4,
    WrongAggregation = 5,
    WrongTimeRange = 6,
    MisunderstoodQuestion = 7,
    Other = 8
}
export enum McpPatternStatus {
    Pending = 0,
    Approved = 1,
    Rejected = 2,
    AutoApproved = 3,
    NeedsEvidence = 4
}
export enum McpPatternType {
    CommonQuery = 0,
    ColumnClarification = 1,
    JoinPattern = 2,
    SchemaCorrection = 3,
    BusinessTermMapping = 4,
    DocumentationGap = 5
}
export enum McpUserVerdict {
    Unset = 0,
    Correct = 1,
    Incorrect = 2
}
export enum MigrationMode {
    Insert = 1,
    Upsert = 2,
    Truncate = 3
}
export enum MigrationStatus {
    Queued = 1,
    Running = 2,
    Completed = 3,
    Failed = 4,
    Cancelled = 5,
    PartialSuccess = 6
}
export enum NotificationStatus {
    Created = 1,
    NotificationSent = 2,
    NotificationSilenced = 3,
    NoResults = 4,
    Timeout = 5,
    BelowThreshold = 6,
    Failed = 7,
    Skipped = 8
}
export enum NotificationTrigger {
    OnResultCountChange = 1,
    Always = 2,
    OnResultCountIncrease = 3
}
export enum NotificationType {
    Teams = 1,
    Email = 2,
    Jira = 3,
    Slack = 4,
    Webhook = 5
}
export enum OwnedResourceKind {
    Query = 0,
    Subscription = 1,
    DataContract = 2,
    Recipient = 3,
    MigrationJob = 4
}
export enum ParameterType {
    Number = 1,
    DateTime = 2,
    String = 3
}
export enum ProjectDocSectionType {
    ProjectOverview = 0,
    BusinessDomains = 1,
    DataModel = 2,
    DataFlows = 3,
    CodeLineage = 4,
    DataQuality = 5,
    ApiDocumentation = 6,
    Glossary = 7
}
export enum ProjectMembershipManagement {
    Beacon = 1,
    Host = 2,
    Unavailable = 3
}
export enum ProjectMemberSource {
    Manual = 0,
    IdentityProvider = 1
}
export enum ProjectRole {
    Viewer = 1,
    Editor = 2,
    ProjectAdmin = 3
}
export enum QueryExecutionLogStatus {
    Started = 1,
    Succeeded = 2,
    Failed = 3,
    Cancelled = 4,
    TimedOut = 5,
    Abandoned = 6
}
export enum QueryVersionStatus {
    Active = 1,
    Archived = 2,
    PendingApproval = 3,
    Rejected = 4,
    Superseded = 5
}
export enum SchemaRelationshipCardinality {
    Unknown = 0,
    OneToOne = 1,
    OneToMany = 2,
    ManyToMany = 3
}
export enum SchemaRelationshipOrigin {
    ForeignKey = 0,
    Inferred = 1,
    Manual = 2
}
export enum StepDiffType {
    Unchanged = 0,
    Modified = 1,
    Added = 2,
    Removed = 3
}
export enum TaskPriority {
    Critical = 1,
    High = 2,
    Normal = 3,
    Low = 4
}
export enum WebsiteReadMode {
    StartUrl = 1,
    Sitemap = 2
}
