using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using BudgetApp.Core.Interfaces;
using BudgetApp.Infrastructure.Data;

namespace BudgetApp.Infrastructure.Repositories;

public class Repository<T> : IRepository<T> where T : class
{
    protected readonly BudgetDbContext _context;
    protected readonly DbSet<T> _dbSet;

    public Repository(BudgetDbContext context)
    {
        _context = context;
        _dbSet = context.Set<T>();
    }

    public virtual async Task<T?> GetByIdAsync(int id)
    {
        // FindAsync ignores global query filters, so a cross-workspace id would leak.
        return await _dbSet.FirstOrDefaultAsync(BuildIdPredicate(id));
    }

    public virtual async Task<IEnumerable<T>> GetAllAsync()
    {
        return await _dbSet.ToListAsync();
    }

    public virtual async Task<IEnumerable<T>> FindAsync(Expression<Func<T, bool>> predicate)
    {
        return await _dbSet.Where(predicate).ToListAsync();
    }

    public virtual async Task<IEnumerable<T>> FindUnfilteredAsync(Expression<Func<T, bool>> predicate)
    {
        // Plan filters are ignored so overlay code can see real + plan rows.
        // Workspace filters stay on: IgnoreQueryFilters would otherwise return every tenant.
        IQueryable<T> query = _dbSet.IgnoreQueryFilters().Where(predicate);
        if (typeof(IWorkspaceScoped).IsAssignableFrom(typeof(T)))
        {
            if (_context.CurrentWorkspaceId is not int workspaceId)
                return [];
            query = query.Where(entity => EF.Property<int>(entity, "WorkspaceId") == workspaceId);
        }

        return await query.ToListAsync();
    }

    public virtual async Task<T?> FirstOrDefaultAsync(Expression<Func<T, bool>> predicate)
    {
        return await _dbSet.FirstOrDefaultAsync(predicate);
    }

    public virtual async Task<T?> GetByIdNoTrackingAsync(int id)
    {
        return await _dbSet.AsNoTracking().FirstOrDefaultAsync(BuildIdPredicate(id));
    }

    public virtual async Task<IEnumerable<T>> GetAllNoTrackingAsync()
    {
        return await _dbSet.AsNoTracking().ToListAsync();
    }

    private static Expression<Func<T, bool>> BuildIdPredicate(int id)
    {
        var param = Expression.Parameter(typeof(T), "e");
        var idProp = Expression.Property(param, "Id");
        var idConst = Expression.Constant(id);
        return Expression.Lambda<Func<T, bool>>(Expression.Equal(idProp, idConst), param);
    }

    public virtual async Task<T> AddAsync(T entity)
    {
        await _dbSet.AddAsync(entity);
        return entity;
    }

    public virtual async Task<IEnumerable<T>> AddRangeAsync(IEnumerable<T> entities)
    {
        await _dbSet.AddRangeAsync(entities);
        return entities;
    }

    public virtual Task UpdateAsync(T entity)
    {
        // Get the entity's Id value
        var entityEntry = _context.Entry(entity);
        var idProperty = entityEntry.Property("Id");
        var idValue = idProperty?.CurrentValue;

        if (idValue != null)
        {
            // Check if the entity is already being tracked
            var local = _context.Set<T>()
                .Local
                .FirstOrDefault(e => _context.Entry(e).Property("Id").CurrentValue?.Equals(idValue) == true);

            if (local != null)
            {
                // Detach the existing tracked entity
                _context.Entry(local).State = EntityState.Detached;
            }
        }

        // Now attach and mark as modified
        _dbSet.Update(entity);
        return Task.CompletedTask;
    }

    public virtual Task DeleteAsync(T entity)
    {
        _dbSet.Remove(entity);
        return Task.CompletedTask;
    }

    public virtual async Task DeleteAsync(int id)
    {
        var entity = await GetByIdAsync(id);
        if (entity != null)
        {
            _dbSet.Remove(entity);
        }
    }

    public virtual async Task<int> CountAsync()
    {
        return await _dbSet.CountAsync();
    }

    public virtual async Task<int> CountAsync(Expression<Func<T, bool>> predicate)
    {
        return await _dbSet.CountAsync(predicate);
    }

    public virtual async Task<bool> ExistsAsync(Expression<Func<T, bool>> predicate)
    {
        return await _dbSet.AnyAsync(predicate);
    }
}
