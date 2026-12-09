using DriveOps.Model.Entity;

namespace DriveOps.Application.Interfaces
{
    public interface ITripRepository : IRepository<Trip>
    {
        Task<IEnumerable<Trip>> GetAllTripsAsync(int page = 1, int pageSize = 20);
        Task<int> CountAllTripsAsync();
        Task<IEnumerable<Trip>> GetByCustomerIdAsync(Guid customerId, int page = 1, int pageSize = 20);
        Task<IEnumerable<Trip>> GetByDriverIdAsync(Guid driverId, int page = 1, int pageSize = 20);
        Task<IEnumerable<Trip>> GetActiveTripsByDriverIdAsync(Guid driverId, int page = 1, int pageSize = 20);
        Task<int> CountActiveTripsByDriverIdAsync(Guid driverId);
        Task<IEnumerable<Trip>> GetActiveTripsByCustomerIdAsync(Guid customerId);
        Task<IEnumerable<Trip>> GetOpenTripsAsync(int page = 1, int pageSize = 20);
        Task<int> CountOpenTripsAsync();
        Task<Trip?> GetWithDetailsAsync(Guid tripId);
        Task<int> CountByCustomerIdAsync(Guid customerId);
        Task<int> CountByDriverIdAsync(Guid driverId);
        Task<int> CountByVehicleIdAsync(Guid vehicleId);
        Task<List<int>> GetCompletedCustomerRatingsByDriverIdAsync(Guid driverId, Guid? excludeTripId = null);
        Task<bool> HasActiveTripForDriverAsync(Guid driverId, Guid? excludeTripId = null);
        Task<bool> HasActiveTripForVehicleAsync(Guid vehicleId, Guid? excludeTripId = null);
    }
}
