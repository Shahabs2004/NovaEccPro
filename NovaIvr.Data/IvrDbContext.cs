using Microsoft.EntityFrameworkCore;
using NovaIvr.Data.Entities;

namespace NovaIvr.Data;

/// <summary>The IVR tables. The connection string comes from the caller, never from this code.</summary>
public sealed class IvrDbContext : DbContext
{
    public IvrDbContext(DbContextOptions<IvrDbContext> options)
        : base(options)
    {
    }

    internal DbSet<WorkflowEntity> Workflows => Set<WorkflowEntity>();

    internal DbSet<WorkflowDraftEntity> WorkflowDrafts => Set<WorkflowDraftEntity>();

    internal DbSet<WorkflowVersionEntity> WorkflowVersions => Set<WorkflowVersionEntity>();

    internal DbSet<EntryPointEntity> EntryPoints => Set<EntryPointEntity>();

    internal DbSet<BlacklistEntity> Blacklist => Set<BlacklistEntity>();

    internal DbSet<CallEntity> Calls => Set<CallEntity>();

    internal DbSet<CallVariableEntity> CallVariables => Set<CallVariableEntity>();

    internal DbSet<CallEventEntity> CallEvents => Set<CallEventEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<WorkflowEntity>(entity =>
        {
            entity.ToTable("Workflow");
            entity.HasKey(w => w.Id);
            entity.Property(w => w.Name).HasMaxLength(200).IsRequired();
            entity.HasIndex(w => w.Name).IsUnique();
            entity.Property(w => w.Description).HasMaxLength(1000);
            entity.Property(w => w.CreatedUtc).HasColumnType("datetime2");
            entity.Property(w => w.UpdatedUtc).HasColumnType("datetime2");

            // A filtered unique index keeps at most one workflow with the default marker.
            entity.HasIndex(w => w.IsDefault).IsUnique().HasFilter("[IsDefault] IS NOT NULL");
        });

        modelBuilder.Entity<WorkflowDraftEntity>(entity =>
        {
            entity.ToTable("WorkflowDraft");
            entity.HasKey(d => d.WorkflowId);
            entity.Property(d => d.DefinitionJson).IsRequired();
            entity.Property(d => d.UpdatedUtc).HasColumnType("datetime2");
            entity.Property(d => d.UpdatedBy).HasMaxLength(200);
            entity.HasOne(d => d.Workflow)
                .WithMany()
                .HasForeignKey(d => d.WorkflowId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<WorkflowVersionEntity>(entity =>
        {
            entity.ToTable("WorkflowVersion");
            entity.HasKey(v => v.Id);
            entity.Property(v => v.DefinitionJson).IsRequired();
            entity.Property(v => v.PublishedUtc).HasColumnType("datetime2");
            entity.Property(v => v.PublishedBy).HasMaxLength(200);
            entity.Property(v => v.Note).HasMaxLength(500);
            entity.HasIndex(v => new { v.WorkflowId, v.VersionNumber }).IsUnique();
            entity.HasOne(v => v.Workflow)
                .WithMany()
                .HasForeignKey(v => v.WorkflowId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<EntryPointEntity>(entity =>
        {
            entity.ToTable("EntryPoint");
            entity.HasKey(e => e.CalledNumber);
            entity.Property(e => e.CalledNumber).HasMaxLength(64);
            entity.Property(e => e.Enabled).HasDefaultValue(true);
            entity.HasOne(e => e.Workflow)
                .WithMany()
                .HasForeignKey(e => e.WorkflowId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<BlacklistEntity>(entity =>
        {
            entity.ToTable("Blacklist");
            entity.HasKey(b => b.Number);
            entity.Property(b => b.Number).HasMaxLength(32);
            entity.Property(b => b.Note).HasMaxLength(200);
            entity.Property(b => b.CreatedUtc).HasColumnType("datetime2");
            entity.Property(b => b.CreatedBy).HasMaxLength(100);
        });

        modelBuilder.Entity<CallEntity>(entity =>
        {
            entity.ToTable("Call");
            entity.HasKey(c => c.Id);
            entity.Property(c => c.SipCallId).HasMaxLength(256).IsRequired();
            entity.Property(c => c.CallerNumber).HasMaxLength(64);
            entity.Property(c => c.CalledNumber).HasMaxLength(64);
            entity.Property(c => c.StartUtc).HasColumnType("datetime2");
            entity.Property(c => c.AnswerUtc).HasColumnType("datetime2");
            entity.Property(c => c.EndUtc).HasColumnType("datetime2");
            entity.Property(c => c.Status).HasConversion<string>().HasMaxLength(20);
            entity.Property(c => c.EndReason).HasMaxLength(500);
            entity.HasIndex(c => c.StartUtc);
            entity.HasIndex(c => c.CallerNumber);
            entity.HasOne<WorkflowEntity>()
                .WithMany()
                .HasForeignKey(c => c.WorkflowId)
                .OnDelete(DeleteBehavior.NoAction);
        });

        modelBuilder.Entity<CallVariableEntity>(entity =>
        {
            entity.ToTable("CallVariable");
            entity.HasKey(v => v.Id);
            entity.Property(v => v.Name).HasMaxLength(100).IsRequired();
            entity.Property(v => v.Type).HasMaxLength(10).IsRequired();
            entity.Property(v => v.Value).IsRequired();
            entity.HasIndex(v => v.CallId);
            entity.HasOne(v => v.Call)
                .WithMany(c => c.Variables)
                .HasForeignKey(v => v.CallId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<CallEventEntity>(entity =>
        {
            entity.ToTable("CallEvent");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.TimeUtc).HasColumnType("datetime2");
            entity.Property(e => e.StepId).HasMaxLength(100).IsRequired();
            entity.Property(e => e.StepType).HasMaxLength(50).IsRequired();
            entity.Property(e => e.Outcome).HasMaxLength(50);
            entity.HasIndex(e => e.CallId);
            entity.HasOne(e => e.Call)
                .WithMany(c => c.Events)
                .HasForeignKey(e => e.CallId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }
}
