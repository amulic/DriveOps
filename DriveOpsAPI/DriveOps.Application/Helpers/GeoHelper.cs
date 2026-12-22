using DriveOps.Model.Entity;

namespace DriveOps.Application.Helpers
{
    public static class GeoHelper
    {
        private const double EarthRadiusKm = 6371.0;
        private const double MinPointMeters = 3.0;
        private const double MaxTeleportKm = 1.0;

        /// <summary>Haversine distance between two coordinates in kilometres.</summary>
        public static double DistanceKm(decimal lat1, decimal lon1, decimal lat2, decimal lon2)
        {
            double dLat = ToRadians((double)(lat2 - lat1));
            double dLon = ToRadians((double)(lon2 - lon1));

            double a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2)
                + Math.Cos(ToRadians((double)lat1)) * Math.Cos(ToRadians((double)lat2))
                * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);

            return 2 * EarthRadiusKm * Math.Asin(Math.Sqrt(a));
        }

        /// <summary>
        /// Distance of a recorded route in kilometres. Consecutive points closer than
        /// ~3 m (GPS jitter) or farther than 1 km (teleport/outlier) are skipped,
        /// mirroring the driver app's distance tracker.
        /// </summary>
        public static decimal RouteDistanceKm(IEnumerable<TripRoute> points)
        {
            decimal totalKm = 0m;
            TripRoute? previous = null;

            foreach (var point in points.OrderBy(p => p.Timestamp ?? DateTime.MinValue))
            {
                if (previous != null)
                {
                    var segmentKm = DistanceKm(
                        previous.Latitude, previous.Longitude,
                        point.Latitude, point.Longitude);
                    var segmentMeters = segmentKm * 1000.0;
                    if (segmentMeters > MinPointMeters && segmentKm < MaxTeleportKm)
                        totalKm += (decimal)segmentKm;
                }
                previous = point;
            }

            return totalKm;
        }

        private static double ToRadians(double degrees) => degrees * Math.PI / 180.0;
    }
}
