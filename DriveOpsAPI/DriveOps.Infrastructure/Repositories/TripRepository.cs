using DriveOps.Application.Interfaces;
using DriveOps.Infrastructure.Persistence;
using DriveOps.Model.Entity;
using DriveOps.Model.Enums;
using Microsoft.EntityFrameworkCore;

namespace DriveOps.Infrastructure.Repositories
{
    internal class TripRepository : Repository<Trip>, ITripRepository
    {
        public TripRepository(ApplicationDbContext context) : base(context) { }

        public async Task<IEnumerable<Trip>> GetAllTripsAsync(int page = 1, int pageSize = 20)
        {
            return await _dbSet
                .Include(t => t.Customer)
                .Include(t => t.Driver)
                .Include(t => t.Vehicle)
                .OrderByDescending(t => t.RequestedAt)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToListAsync();
        }

        public async Task<int> CountAllTripsAsync()
        {
            return await _dbSet.CountAsync();
        }

        public async Task<IEnumerable<Trip>> GetActiveTripsByDriverIdAsync(Guid driverId, int page, int pageSize)
        {
            return await _dbSet
                .Include(t => t.Customer)
                .Include(t => t.Vehicle)
                .Where(t => t.DriverId == driverId
                    && (t.TripStatus == TripStatus.Assigned
                        || t.TripStatus == TripStatus.DriverEnRoute
                        || t.TripStatus == TripStatus.InProgress))
                .OrderByDescending(t => t.RequestedAt)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToListAsync();
        }

        public async Task<int> CountActiveTripsByDriverIdAsync(Guid driverId)
        {
            return await _dbSet.CountAsync(t => t.DriverId == driverId
                && (t.TripStatus == TripStatus.Assigned
                    || t.TripStatus == TripStatus.DriverEnRoute
                    || t.TripStatus == TripStatus.InProgress));
        }

        public async Task<IEnumerable<Trip>> GetActiveTripsByCustomerIdAsync(Guid customerId)
        {
            // A future reservation does not count as a currently active trip; it
            // becomes active automatically once its scheduled time is reached.
            var now = DateTime.UtcNow;
            return await _dbSet
                .Where(t => t.CustomerId == customerId
                    && (t.TripStatus == TripStatus.Requested
                        || t.TripStatus == TripStatus.Assigned
                        || t.TripStatus == TripStatus.DriverEnRoute
                        || t.TripStatus == TripStatus.InProgress)
                    && (t.ScheduledAt == null || t.ScheduledAt <= now))
                .OrderByDescending(t => t.RequestedAt)
                .ToListAsync();
        }

        public async Task<IEnumerable<Trip>> GetOpenTripsAsync(int page, int pageSize)
        {
            var now = DateTime.UtcNow;
            return await _dbSet
                .Include(t => t.Customer)
                .Where(t => t.TripStatus == TripStatus.Requested
                    && t.DriverId == null
                    && (t.ScheduledAt == null || t.ScheduledAt <= now))
                .OrderByDescending(t => t.RequestedAt)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToListAsync();
        }

        public async Task<int> CountOpenTripsAsync()
        {
            var now = DateTime.UtcNow;
            return await _dbSet.CountAsync(t => t.TripStatus == TripStatus.Requested
                && t.DriverId == null
                && (t.ScheduledAt == null || t.ScheduledAt <= now));
        }

        public async Task<IEnumerable<Trip>> GetByCustomerIdAsync(Guid customerId, int page = 1, int pageSize = 20)
        {
            return await _dbSet
                .Include(t => t.Driver)
                .Include(t => t.Vehicle)
                .Where(t => t.CustomerId == customerId)
                .OrderByDescending(t => t.RequestedAt)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToListAsync();
        }

        public async Task<IEnumerable<Trip>> GetByDriverIdAsync(Guid driverId, int page = 1, int pageSize = 20)
        {
            return await _dbSet
                .Include(t => t.Customer)
                .Include(t => t.Vehicle)
                .Where(t => t.DriverId == driverId)
                .OrderByDescending(t => t.RequestedAt)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToListAsync();
        }

        public async Task<int> CountByCustomerIdAsync(Guid customerId)
        {
            return await _dbSet.CountAsync(t => t.CustomerId == customerId);
        }

        public async Task<int> CountByDriverIdAsync(Guid driverId)
        {
            return await _dbSet.CountAsync(t => t.DriverId == driverId);
        }

        public async Task<int> CountByVehicleIdAsync(Guid vehicleId)
        {
            return await _dbSet.CountAsync(t => t.VehicleId == vehicleId);
        }

        public async Task<List<int>> GetCompletedCustomerRatingsByDriverIdAsync(
            Guid driverId, Guid? excludeTripId = null)
        {
            var query = _dbSet
                .Where(t => t.DriverId == driverId
                    && t.TripStatus == TripStatus.Completed
                    && t.CustomerRating != null);

            if (excludeTripId.HasValue)
                query = query.Where(t => t.Id != excludeTripId.Value);

            return await query
                .Select(t => t.CustomerRating!.Value)
                .ToListAsync();
        }

        public async Task<bool> HasActiveTripForDriverAsync(Guid driverId, Guid? excludeTripId = null)
        {
            var query = _dbSet.Where(t => t.DriverId == driverId
                && (t.TripStatus == TripStatus.Assigned
                    || t.TripStatus == TripStatus.DriverEnRoute
                    || t.TripStatus == TripStatus.InProgress));
            if (excludeTripId.HasValue)
                query = query.Where(t => t.Id != excludeTripId.Value);
            return await query.AnyAsync();
        }

        public async Task<bool> HasActiveTripForVehicleAsync(Guid vehicleId, Guid? excludeTripId = null)
        {
            var query = _dbSet.Where(t => t.VehicleId == vehicleId
                && (t.TripStatus == TripStatus.Assigned
                    || t.TripStatus == TripStatus.DriverEnRoute
                    || t.TripStatus == TripStatus.InProgress));
            if (excludeTripId.HasValue)
                query = query.Where(t => t.Id != excludeTripId.Value);
            return await query.AnyAsync();
        }

        public async Task<Trip?> GetWithDetailsAsync(Guid tripId)
        {
            return await _dbSet
                .Include(t => t.Customer)
                .Include(t => t.Driver)
                .Include(t => t.Vehicle)
                .Include(t => t.TripRoutes.OrderBy(r => r.Timestamp))
                .FirstOrDefaultAsync(t => t.Id == tripId);
        }
    }
}
