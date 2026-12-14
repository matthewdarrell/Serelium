using BudgetApp.Application.DTOs;
using BudgetApp.Application.Interfaces;
using BudgetApp.Core.Common;
using BudgetApp.Core.Entities;
using BudgetApp.Core.Interfaces;

namespace BudgetApp.Application.Services;

public class FeedbackService : IFeedbackService
{
    public const int MaxPerHour = 20;
    public const int MaxPerDay = 200;
    public const int MaxListLimit = 200;
    public const int MaxTitleLength = 150;
    public const int MaxDescriptionLength = 4000;
    public const int MaxContextLength = 1000;
    public const int MaxAgentNameLength = 100;
    public const int MaxAdminNoteLength = 2000;

    public static readonly TimeSpan HourWindow = TimeSpan.FromHours(1);
    public static readonly TimeSpan DayWindow = TimeSpan.FromHours(24);
    public static readonly TimeSpan DuplicateWindow = TimeSpan.FromHours(24);

    private readonly IUnitOfWork _unitOfWork;
    private readonly IWorkspaceContext _workspace;

    public FeedbackService(IUnitOfWork unitOfWork, IWorkspaceContext workspace)
    {
        _unitOfWork = unitOfWork;
        _workspace = workspace;
    }

    public async Task<FeedbackItem> SubmitAsync(FeedbackDraft draft)
    {
        var workspaceId = RequireWorkspace();
        var type = FeedbackKinds.CanonicalType(draft.Type)
            ?? throw new ArgumentException("Type must be FeatureRequest, Bug, Complaint, or Other.");
        var source = FeedbackKinds.CanonicalSource(draft.Source)
            ?? throw new ArgumentException("Source must be Agent or User.");
        var title = RequireText(draft.Title, "Title", MaxTitleLength);
        var description = RequireText(draft.Description, "Description", MaxDescriptionLength);
        var severity = OptionalCanonical(draft.Severity, FeedbackKinds.CanonicalSeverity, "Severity must be Low, Medium, High, or Critical.");
        var context = OptionalText(draft.Context, "Context", MaxContextLength);
        var agentName = OptionalText(draft.AgentName, "Agent name", MaxAgentNameLength);

        if (FeedbackGuard.ContainsApiKey(title) || FeedbackGuard.ContainsApiKey(description))
            throw new ArgumentException("Feedback must not include an API key.");

        var now = DateTime.UtcNow;
        var hourCount = await _unitOfWork.FeedbackItems.CountAsync(item => item.CreatedUtc >= now - HourWindow);
        var dayCount = await _unitOfWork.FeedbackItems.CountAsync(item => item.CreatedUtc >= now - DayWindow);
        if (hourCount >= MaxPerHour || dayCount >= MaxPerDay)
            throw new FeedbackRateLimitException(MaxPerHour, MaxPerDay);

        var duplicateCutoff = now - DuplicateWindow;
        var duplicate = await _unitOfWork.FeedbackItems.FirstOrDefaultAsync(item =>
            item.Type == type && item.Title == title && item.Description == description && item.CreatedUtc >= duplicateCutoff);
        if (duplicate != null)
            throw new FeedbackDuplicateException(duplicate.Id, (int)DuplicateWindow.TotalHours);

        var item = new FeedbackItem
        {
            WorkspaceId = workspaceId,
            Type = type,
            Source = source,
            Title = title,
            Description = description,
            Severity = severity,
            Context = context,
            AgentName = agentName,
            SubmittedByUserId = string.IsNullOrEmpty(_workspace.UserId) ? null : _workspace.UserId,
            ApiKeyId = draft.ApiKeyId is > 0 ? draft.ApiKeyId : null,
            Status = FeedbackKinds.New,
            CreatedUtc = now,
            UpdatedUtc = now
        };

        await _unitOfWork.FeedbackItems.AddAsync(item);
        await _unitOfWork.SaveChangesAsync();
        return item;
    }

    public async Task<IReadOnlyList<FeedbackItem>> ListAsync(string? status, int limit, int offset)
    {
        RequireWorkspace();
        if (limit < 1 || limit > MaxListLimit)
            throw new ArgumentException($"Limit must be between 1 and {MaxListLimit}.");
        if (offset < 0)
            throw new ArgumentException("Offset must be zero or greater.");

        string? canonical = null;
        if (!string.IsNullOrWhiteSpace(status))
        {
            canonical = FeedbackKinds.CanonicalStatus(status)
                ?? throw new ArgumentException("Status must be New, Triaged, Planned, Done, or WontFix.");
        }

        var rows = await _unitOfWork.FeedbackItems.GetAllAsync();
        IEnumerable<FeedbackItem> query = rows;
        if (canonical != null)
            query = query.Where(item => item.Status == canonical);

        return query
            .OrderByDescending(item => item.CreatedUtc)
            .ThenByDescending(item => item.Id)
            .Skip(offset)
            .Take(limit)
            .ToList();
    }

    public Task<FeedbackItem?> GetAsync(int id) =>
        _unitOfWork.FeedbackItems.GetByIdAsync(id);

    public async Task<IReadOnlyList<FeedbackAdminItem>> ListForAdminAsync()
    {
        EnsureAdmin();
        var rows = await _unitOfWork.FeedbackItems.ListAcrossWorkspacesAsync();
        return rows.Select(row => new FeedbackAdminItem
        {
            Id = row.Item.Id,
            WorkspaceId = row.Item.WorkspaceId,
            WorkspaceName = row.WorkspaceName,
            Type = row.Item.Type,
            Source = row.Item.Source,
            Severity = row.Item.Severity,
            Title = row.Item.Title,
            Description = row.Item.Description,
            Context = row.Item.Context,
            AgentName = row.Item.AgentName,
            Status = row.Item.Status,
            AdminNote = row.Item.AdminNote,
            CreatedUtc = row.Item.CreatedUtc,
            UpdatedUtc = row.Item.UpdatedUtc
        }).ToList();
    }

    public async Task UpdateForAdminAsync(int id, string status, string? adminNote)
    {
        EnsureAdmin();
        var canonical = FeedbackKinds.CanonicalStatus(status)
            ?? throw new ArgumentException("Status must be New, Triaged, Planned, Done, or WontFix.");
        var note = OptionalText(adminNote, "Admin note", MaxAdminNoteLength);

        var item = await _unitOfWork.FeedbackItems.FindAcrossWorkspacesAsync(id)
            ?? throw new InvalidOperationException("Feedback was not found.");

        item.Status = canonical;
        item.AdminNote = note;
        item.UpdatedUtc = DateTime.UtcNow;
        await _unitOfWork.SaveChangesAsync();
    }

    private int RequireWorkspace() =>
        _workspace.WorkspaceId is int workspaceId && workspaceId > 0
            ? workspaceId
            : throw new InvalidOperationException("No workspace is selected.");

    private void EnsureAdmin()
    {
        if (!_workspace.IsSystemAdmin)
            throw new UnauthorizedAccessException("System admin only.");
    }

    private static string RequireText(string? value, string name, int max)
    {
        var trimmed = value?.Trim() ?? "";
        if (trimmed.Length == 0)
            throw new ArgumentException($"{name} is required.");
        if (trimmed.Length > max)
            throw new ArgumentException($"{name} must be at most {max} characters.");
        return trimmed;
    }

    private static string? OptionalText(string? value, string name, int max)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var trimmed = value.Trim();
        if (trimmed.Length > max)
            throw new ArgumentException($"{name} must be at most {max} characters.");
        return trimmed;
    }

    private static string? OptionalCanonical(string? value, Func<string?, string?> canonical, string error)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        return canonical(value) ?? throw new ArgumentException(error);
    }
}
