using DriveOps.Application.DTOs;
using DriveOps.Application.Helpers;
using DriveOps.Application.Interfaces;
using DriveOps.Model.Entity;
using ModelEnums = DriveOps.Model.Enums;

namespace DriveOps.Application.Services
{
    public class DriverRecommendationService : IDriverRecommendationService
    {
        private const decimal PrimaryRadiusKm = 10m;
        private const decimal FallbackRadiusKm = 20m;
        private const int MaxCandidates = 200;

        private const double DistanceWeight = 0.35;
        private const double RatingWeight = 0.20;
        private const double HistoricalWeight = 0.25;
        private const double WorkingHoursWeight = 0.15;
        private const double DispatcherPreferenceWeight = 0.05;

        private readonly ITripRepository _tripRepository;
        private readonly IDriverRepository _driverRepository;
        private readonly IVehicleRepository _vehicleRepository;

        public DriverRecommendationService(
            ITripRepository tripRepository,
            IDriverRepository driverRepository,
            IVehicleRepository vehicleRepository)
        {
            _tripRepository = tripRepository;
            _driverRepository = driverRepository;
            _vehicleRepository = vehicleRepository;
        }

        public async Task<IEnumerable<RecommendedDriverDto>> GetRecommendedDriversAsync(Guid tripId, int count = 5)
        {
            var trip = await _tripRepository.GetByIdAsync(tripId)
                ?? throw new KeyNotFoundException($"Trip {tripId} not found.");

            // Assignment (AssignDriverAsync) only accepts Requested trips, so the
            // recommendation endpoint must not offer drivers for any other state.
            if (trip.TripStatus != ModelEnums.TripStatus.Requested)
                throw new InvalidOperationException("Trip is not in an assignable state.");

            var nowUtc = DateTime.UtcNow;

            // Availability is a hard filter: both status and coordinates are checked in SQL.
            // The bounding box is only an optimization; actual Haversine distance is applied below.
            var candidates = await _driverRepository.GetNearbyDriversAsync(
                trip.PickupLatitude, trip.PickupLongitude, FallbackRadiusKm, 1, MaxCandidates);

            var measured = candidates
                .Where(d => d.CurrentLatitude.HasValue && d.CurrentLongitude.HasValue)
                .Select(d => new MeasuredCandidate(
                    d,
                    GeoHelper.DistanceKm(
                        d.CurrentLatitude!.Value, d.CurrentLongitude!.Value,
                        trip.PickupLatitude, trip.PickupLongitude)))
                .Where(c => c.DistanceKm <= (double)FallbackRadiusKm)
                .ToList();

            var maxTotalTrips = measured
                .Select(c => c.Driver.TotalTrips ?? 0)
                .DefaultIfEmpty(0)
                .Max();

            var scored = measured
                .Select(c => BuildRecommendation(c, maxTotalTrips, nowUtc))
                .ToList();

            // Primary candidates (actual distance <= 10 km) are the base list.
            var primary = scored
                .Where(d => !d.IsFallback)
                .OrderByDescending(d => d.Score)
                .Take(count)
                .ToList();

            // Fallback candidates (10-20 km) are appended only when primary cannot fill the request.
            if (primary.Count < count)
            {
                primary.AddRange(scored
                    .Where(d => d.IsFallback)
                    .OrderByDescending(d => d.Score)
                    .Take(count - primary.Count));
            }

            // Assignment requires a vehicleId. Prefer the driver's own assigned vehicle
            // (assignment is independent from trip usage); fall back to an unassigned
            // available spare so a recommendation keeps its Assign action whenever the
            // fleet can actually serve it.
            var spareVehicle = await _vehicleRepository.GetUnassignedAvailableVehicleAsync();

            for (var i = 0; i < primary.Count; i++)
            {
                var dto = primary[i];
                var vehicle = await _vehicleRepository.GetAssignedAvailableVehicleAsync(dto.DriverId)
                    ?? spareVehicle;

                if (vehicle != null)
                {
                    primary[i] = dto with { VehicleId = vehicle.Id, VehiclePlate = vehicle.LicensePlate };
                }
            }

            return primary;
        }

        private static RecommendedDriverDto BuildRecommendation(
            MeasuredCandidate candidate,
            int maxTotalTrips,
            DateTime nowUtc)
        {
            var driver = candidate.Driver;
            var isFallback = candidate.DistanceKm > (double)PrimaryRadiusKm;
            var tierRadiusKm = isFallback ? (double)FallbackRadiusKm : (double)PrimaryRadiusKm;

            var distanceScore = Math.Max(0, 1 - candidate.DistanceKm / tierRadiusKm);
            var ratingScore = (double)((driver.Rating ?? 5.0m) / 5.0m);
            var historicalScore = maxTotalTrips > 0
                ? (double)(driver.TotalTrips ?? 0) / maxTotalTrips
                : 0.5;
            var workingHoursScore = GetAvailabilityScore(driver.LastLocationUpdate, nowUtc);
            const double dispatcherPreferenceScore = 0.5;

            var score =
                DistanceWeight * distanceScore +
                RatingWeight * ratingScore +
                HistoricalWeight * historicalScore +
                WorkingHoursWeight * workingHoursScore +
                DispatcherPreferenceWeight * dispatcherPreferenceScore;

            return new RecommendedDriverDto
            {
                DriverId = driver.Id,
                DriverName = $"{driver.FirstName} {driver.LastName}".Trim(),
                Rating = driver.Rating,
                TotalTrips = driver.TotalTrips,
                CurrentLatitude = driver.CurrentLatitude,
                CurrentLongitude = driver.CurrentLongitude,
                DistanceKm = candidate.DistanceKm,
                DistanceScore = distanceScore,
                RatingScore = ratingScore,
                HistoricalScore = historicalScore,
                WorkingHoursScore = workingHoursScore,
                DispatcherPreferenceScore = dispatcherPreferenceScore,
                IsFallback = isFallback,
                Score = score
            };
        }

        private static double GetAvailabilityScore(DateTime? lastLocationUpdate, DateTime nowUtc)
        {
            if (!lastLocationUpdate.HasValue)
                return 0.5;

            var age = nowUtc - lastLocationUpdate.Value;
            if (age <= TimeSpan.FromMinutes(15))
                return 1.0;
            if (age <= TimeSpan.FromHours(1))
                return 0.5;
            return 0.0;
        }

        private sealed record MeasuredCandidate(Driver Driver, double DistanceKm);
    }
}
