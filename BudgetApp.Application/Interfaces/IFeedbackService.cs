using BudgetApp.Application.DTOs;
using BudgetApp.Core.Entities;

namespace BudgetApp.Application.Interfaces;

public interface IFeedbackService
{
    Task<FeedbackItem> SubmitAsync(FeedbackDraft draft);

    Task<IReadOnlyList<FeedbackItem>> ListAsync(string? status, int limit, int offset);

    Task<FeedbackItem?> GetAsync(int id);

    /// <summary>System admin only. Every workspace, newest first.</summary>
    Task<IReadOnlyList<FeedbackAdminItem>> ListForAdminAsync();

    /// <summary>System admin only. The only status change in the app. Not exposed on the API.</summary>
    Task UpdateForAdminAsync(int id, string status, string? adminNote);
}
