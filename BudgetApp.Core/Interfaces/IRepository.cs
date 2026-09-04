using System.Linq.Expressions;

namespace BudgetApp.Core.Interfaces;

public interface IRepository<T> where T : class
{
    Task<T?> GetByIdAsync(int id);
    Task<IEnumerable<T>> GetAllAsync();
    Task<IEnumerable<T>> FindAsync(Expression<Func<T, bool>> predicate);
    Task<IEnumerable<T>> FindUnfilteredAsync(Expression<Func<T, bool>> predicate);
    Task<T?> FirstOrDefaultAsync(Expression<Func<T, bool>> predicate);

    // NoTracking variants bypass the DbContext identity map. Use for read-only paths
    // (projections, dashboards) where staleness from a concurrent save in a different
    // UnitOfWork would otherwise show cached values. Write paths must continue using
    // the tracked variants.
    Task<T?> GetByIdNoTrackingAsync(int id);
    Task<IEnumerable<T>> GetAllNoTrackingAsync();
    Task<T> AddAsync(T entity);
    Task<IEnumerable<T>> AddRangeAsync(IEnumerable<T> entities);
    Task UpdateAsync(T entity);
    Task DeleteAsync(T entity);
    Task DeleteAsync(int id);
    Task<int> CountAsync();
    Task<int> CountAsync(Expression<Func<T, bool>> predicate);
    Task<bool> ExistsAsync(Expression<Func<T, bool>> predicate);
}
