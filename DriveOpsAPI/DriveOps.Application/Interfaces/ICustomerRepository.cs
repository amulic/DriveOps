using DriveOps.Model.Entity;

namespace DriveOps.Application.Interfaces
{
    public interface ICustomerRepository : IRepository<Customer>
    {
        Task<Customer?> GetByKeycloakIdAsync(Guid keycloakId);
        Task<Customer?> GetByKeycloakIdAsNoTrackingAsync(Guid keycloakId);
        Task<IEnumerable<Customer>> GetAllCustomersAsync(int page = 1, int pageSize = 50);
        Task<int> CountAllCustomersAsync();
    }
}
