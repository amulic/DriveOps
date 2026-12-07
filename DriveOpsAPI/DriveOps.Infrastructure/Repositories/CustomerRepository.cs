using DriveOps.Application.Interfaces;
using DriveOps.Infrastructure.Persistence;
using DriveOps.Model.Entity;
using Microsoft.EntityFrameworkCore;

namespace DriveOps.Infrastructure.Repositories
{
    internal class CustomerRepository : Repository<Customer>, ICustomerRepository
    {
        public CustomerRepository(ApplicationDbContext context) : base(context) { }

        public async Task<Customer?> GetByKeycloakIdAsync(Guid keycloakId)
        {
            return await _dbSet
                .FirstOrDefaultAsync(c => c.KeycloakId == keycloakId);
        }

        public async Task<Customer?> GetByKeycloakIdAsNoTrackingAsync(Guid keycloakId)
        {
            return await _dbSet
                .AsNoTracking()
                .FirstOrDefaultAsync(c => c.KeycloakId == keycloakId);
        }

        public async Task<IEnumerable<Customer>> GetAllCustomersAsync(int page = 1, int pageSize = 50)
        {
            return await _dbSet
                .OrderBy(c => c.Name)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToListAsync();
        }

        public async Task<int> CountAllCustomersAsync()
        {
            return await _dbSet.CountAsync();
        }
    }
}
