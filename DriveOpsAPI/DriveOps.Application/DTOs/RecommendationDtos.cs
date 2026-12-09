namespace DriveOps.Application.DTOs
{
    public record RecommendedDriverDto
    {
        public Guid DriverId { get; init; }
        public string DriverName { get; init; } = null!;
        public decimal? Rating { get; init; }
        public int? TotalTrips { get; init; }
        public decimal? CurrentLatitude { get; init; }
        public decimal? CurrentLongitude { get; init; }
        public double? DistanceKm { get; init; }
        /// <summary>0–1 proximity component; null when the driver has no GPS fix.</summary>
        public double? DistanceScore { get; init; }
        /// <summary>0–1 rating component (rating / 5).</summary>
        public double RatingScore { get; init; }
        /// <summary>0–1 historical volume component (TotalTrips normalized across candidates).</summary>
        public double HistoricalScore { get; init; }
        /// <summary>0–1 availability component derived from GPS freshness.</summary>
        public double WorkingHoursScore { get; init; }
        /// <summary>0–1 dispatcher preference component (currently a neutral placeholder).</summary>
        public double DispatcherPreferenceScore { get; init; }
        /// <summary>True when the driver is outside the primary 10 km radius (10–20 km fallback).</summary>
        public bool IsFallback { get; init; }
        public double Score { get; init; }
        public Guid? VehicleId { get; init; }
        public string? VehiclePlate { get; init; }
    }
}
