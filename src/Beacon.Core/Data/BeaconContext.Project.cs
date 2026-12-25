using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Beacon.Core.Authorization;
using Beacon.Core.Data.Entities;
using Beacon.Core.Data.Entities.Base;
using Beacon.Core.Data.Entities.DataMigration;
using Beacon.Core.Data.Entities.DataQuality;
using Beacon.Core.Data.Entities.Metadata;
using Beacon.Core.Data.Entities.Projects;
using Beacon.Core.Data.Entities.RowSecurity;
using Beacon.Core.Data.Enums;
using Beacon.Core.HostData;
using System.Linq.Expressions;

namespace Beacon.Core.Data;

public abstract partial class BeaconContext
{
    protected void ConfigureProjectEntities(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Project>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Name).HasMaxLength(200).IsRequired();
            entity.Property(e => e.Description).HasMaxLength(2000);

            entity.HasMany(e => e.DataSources)
                .WithOne(e => e.Project)
                .HasForeignKey(e => e.ProjectId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasMany(e => e.Repositories)
                .WithOne(e => e.Project)
                .HasForeignKey(e => e.ProjectId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasMany(e => e.Documentations)
                .WithOne(e => e.Project)
                .HasForeignKey(e => e.ProjectId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(e => e.Name);

            // The project a host's ExposeDbContext / ExposeDocs / endpoint tools attach to is found by this key, never
            // by its (non-unique, user-editable) name. Ordinary projects leave it null.
            entity.Property(e => e.HostManagedKey).HasMaxLength(200);
            entity.HasIndex(e => e.HostManagedKey).IsUnique();

            // Restricted projects are reached through membership only; no store default, every new row sets it.
            entity.Property(e => e.RequiresMembership).IsRequired();
        });

        modelBuilder.Entity<DataSource>(entity =>
        {
            // Host-managed data sources (ExposeDbContext) are keyed by a stable host key; ordinary ones leave it null.
            entity.Property(e => e.HostManagedKey).HasMaxLength(200);
            entity.Property(e => e.HostModelHash).HasMaxLength(64);
            entity.HasIndex(e => e.HostManagedKey).IsUnique();

            // Every new row sets it (false); the migration that added it opened the sources that existed then.
            entity.Property(e => e.OpenWhenUnlinked).IsRequired();
        });

        modelBuilder.Entity<ProjectDataSource>(entity =>
        {
            entity.HasKey(e => e.Id);

            entity.HasOne(e => e.DataSource)
                .WithMany()
                .HasForeignKey(e => e.DataSourceId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasIndex(e => new { e.ProjectId, e.DataSourceId }).IsUnique();

            // LinkedByUserId names a Users.Id without a foreign key, like ProjectMember.AddedByUserId.
        });

        // A user's role in a project. The names are explicit so both providers create the same objects. No check
        // constraint on Role: handlers validate it. AddedByUserId is no foreign key (a second path from Users).
        modelBuilder.Entity<ProjectMember>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("pk_project_members");
            entity.Property(e => e.Role).HasConversion<int>();
            entity.Property(e => e.Source).HasConversion<int>().HasDefaultValue(ProjectMemberSource.Manual);

            entity.HasOne(e => e.Project)
                .WithMany(e => e.Members)
                .HasForeignKey(e => e.ProjectId)
                .OnDelete(DeleteBehavior.Cascade)
                .HasConstraintName("fk_project_members_projects_project_id");

            entity.HasOne(e => e.User)
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade)
                .HasConstraintName("fk_project_members_users_user_id");

            entity.HasIndex(e => new { e.ProjectId, e.UserId })
                .IsUnique()
                .HasDatabaseName("ux_project_members_project_id_user_id");
            entity.HasIndex(e => e.UserId).HasDatabaseName("ix_project_members_user_id");
        });

        modelBuilder.Entity<GitHubRepository>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.RepositoryUrl).HasMaxLength(500).IsRequired();
            entity.Property(e => e.Branch).HasMaxLength(200);
            entity.Property(e => e.ScanCronExpression).HasMaxLength(100);
            entity.Property(e => e.LastScanError).HasMaxLength(4000);

            entity.HasMany(e => e.CodeReferences)
                .WithOne(e => e.GitHubRepository)
                .HasForeignKey(e => e.GitHubRepositoryId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(e => e.ProjectId);
            entity.HasIndex(e => e.ScanStatus);
        });

        modelBuilder.Entity<CodeReference>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.FilePath).HasMaxLength(1000).IsRequired();
            entity.Property(e => e.SchemaName).HasMaxLength(200);
            entity.Property(e => e.TableName).HasMaxLength(200);
            entity.Property(e => e.ColumnName).HasMaxLength(200);
            entity.Property(e => e.CodeSnippet).HasMaxLength(4000);
            entity.Property(e => e.ClassName).HasMaxLength(200);
            entity.Property(e => e.MethodName).HasMaxLength(200);

            entity.HasIndex(e => e.GitHubRepositoryId);
            entity.HasIndex(e => new { e.SchemaName, e.TableName });
            entity.HasIndex(e => e.ReferenceType);
        });

        modelBuilder.Entity<ProjectDocumentation>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.ProjectId);
            entity.HasIndex(e => e.GeneratedAt);
        });

        modelBuilder.Entity<ProjectDocumentationSection>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.SectionType);

            entity.HasOne(e => e.Documentation)
                .WithMany(d => d.Sections)
                .HasForeignKey(e => e.ProjectDocumentationId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ProjectImportedDocument>(entity =>
        {
            // Host-shipped documents (ExposeDocs). Identity is (ProjectId, SourceKey, Path); the unique index covers
            // archived rows too, so the sync loads them with IgnoreQueryFilters and un-archives instead of inserting.
            entity.HasKey(e => e.Id);
            // Key columns sized so the unique index stays under SQL Server's 1700-byte nonclustered key limit.
            entity.Property(e => e.SourceKey).HasMaxLength(ProjectImportedDocument.MaxSourceKeyLength).IsRequired();
            entity.Property(e => e.Path).HasMaxLength(ProjectImportedDocument.MaxPathLength).IsRequired();
            // As long as the path: the folding keeps every character's length.
            entity.Property(e => e.CanonicalPath).HasMaxLength(ProjectImportedDocument.MaxPathLength);
            entity.Property(e => e.Title).HasMaxLength(500).IsRequired();
            entity.Property(e => e.ContentHash).HasMaxLength(64).IsRequired();
            entity.Property(e => e.Content).IsRequired();

            entity.Property(e => e.SourceUrl).HasMaxLength(ProjectImportedDocument.MaxSourceUrlLength);
            entity.Property(e => e.SourceVersion).HasMaxLength(ProjectImportedDocument.MaxSourceVersionLength);
            entity.Property(e => e.HostAudience).HasConversion<int>();

            entity.HasIndex(e => new { e.ProjectId, e.SourceKey, e.Path }).IsUnique();
            entity.HasIndex(e => e.KnowledgeSourceId);

            // A write finds the documents it names here. Not unique: PostgreSQL may already hold paths that differ in case only.
            entity.HasIndex(e => new { e.ProjectId, e.CanonicalPath });

            // A source's live documents and their bytes are counted from this index alone, whatever number is archived.
            // ArchivedTime, null in every entry, is a column of it because SQL Server looks each row up without it.
            entity.HasIndex(e => new { e.ProjectId, e.SourceKey, e.ArchivedTime, e.ContentBytes })
                .HasFilter(Database.ProviderName == HostModelReader.SqlServerProviderName
                    ? "[ArchivedTime] IS NULL"
                    : "archived_time IS NULL");

            entity.HasOne(e => e.Project)
                .WithMany()
                .HasForeignKey(e => e.ProjectId)
                .OnDelete(DeleteBehavior.Cascade);

            // Restrict: a knowledge source is archived, never deleted, and SQL Server refuses a second cascade path.
            entity.HasOne(e => e.KnowledgeSource)
                .WithMany()
                .HasForeignKey(e => e.KnowledgeSourceId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ProjectKnowledgeSource>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Type).HasConversion<int>();
            entity.Property(e => e.Name).HasMaxLength(ProjectKnowledgeSource.MaxNameLength).IsRequired();
            entity.Property(e => e.BaseUrl).HasMaxLength(ProjectKnowledgeSource.MaxBaseUrlLength);
            entity.Property(e => e.WebsiteMode).HasConversion<int?>();
            entity.Property(e => e.SpaceKeys).HasMaxLength(ProjectKnowledgeSource.MaxSpaceKeysLength);
            entity.Property(e => e.LabelFilter).HasMaxLength(ProjectKnowledgeSource.MaxLabelFilterLength);
            entity.Property(e => e.RootPageId).HasMaxLength(ProjectKnowledgeSource.MaxRootPageIdLength);
            entity.Property(e => e.PushKey).HasMaxLength(ProjectKnowledgeSource.MaxPushKeyLength);
            entity.Property(e => e.Audience).HasConversion<int>();
            entity.Property(e => e.CreatedByUserId).HasMaxLength(256);

            entity.HasIndex(e => e.ProjectId);

            // A name is unique among a project's live sources; a removed (archived) source's name can be used again. Filter
            // column names differ per provider (SQL Server keeps PascalCase, PostgreSQL uses snake_case).
            var archivedTimeFilter = Database.ProviderName == HostModelReader.SqlServerProviderName
                ? "[ArchivedTime] IS NULL"
                : "archived_time IS NULL";
            entity.HasIndex(e => new { e.ProjectId, e.Name })
                .IsUnique()
                .HasFilter(archivedTimeFilter);

            // A push key names one live source of the project; a removed source's key can be used again (its documents stay
            // under the removed source's id).
            var pushKeyFilter = Database.ProviderName == HostModelReader.SqlServerProviderName
                ? "[ArchivedTime] IS NULL AND [PushKey] IS NOT NULL"
                : "archived_time IS NULL AND push_key IS NOT NULL";
            entity.HasIndex(e => new { e.ProjectId, e.PushKey })
                .IsUnique()
                .HasFilter(pushKeyFilter);

            // One live source per project holds its question-and-answer pairs. Named, since the project already has an index.
            var questionAnswersFilter = Database.ProviderName == HostModelReader.SqlServerProviderName
                ? $"[ArchivedTime] IS NULL AND [Type] = {(int)KnowledgeSourceType.QuestionAnswers}"
                : $"archived_time IS NULL AND type = {(int)KnowledgeSourceType.QuestionAnswers}";
            entity.HasIndex(e => e.ProjectId, "QuestionAnswers")
                .IsUnique()
                .HasDatabaseName(Database.ProviderName == HostModelReader.SqlServerProviderName
                    ? "IX_ProjectKnowledgeSources_QuestionAnswers"
                    : "ix_project_knowledge_sources_question_answers")
                .HasFilter(questionAnswersFilter);

            entity.HasOne(e => e.Project)
                .WithMany()
                .HasForeignKey(e => e.ProjectId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ProjectKnowledgeSourceApiKey>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => new { e.KnowledgeSourceId, e.ApiKeyId }).IsUnique();
            entity.HasIndex(e => e.ApiKeyId);

            entity.HasOne(e => e.KnowledgeSource)
                .WithMany(e => e.ApiKeys)
                .HasForeignKey(e => e.KnowledgeSourceId)
                .OnDelete(DeleteBehavior.Cascade);

            // Without the key there is nothing left to allow.
            entity.HasOne(e => e.ApiKey)
                .WithMany()
                .HasForeignKey(e => e.ApiKeyId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ProjectDocumentUpload>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Payload).IsRequired();

            // One file waits per source; the task it waits for is named by TaskId.
            entity.HasIndex(e => e.KnowledgeSourceId).IsUnique();

            entity.HasOne(e => e.KnowledgeSource)
                .WithMany()
                .HasForeignKey(e => e.KnowledgeSourceId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ProjectKnowledgeSuggestion>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Question).HasMaxLength(ProjectKnowledgeSuggestion.MaxQuestionLength).IsRequired();
            entity.Property(x => x.Link).HasMaxLength(ProjectImportedDocument.MaxSourceUrlLength);

            entity.HasIndex(x => new { x.ProjectId, x.Kind });

            entity.HasOne(x => x.Project)
                .WithMany()
                .HasForeignKey(x => x.ProjectId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }
}
