namespace DriveOps.RealTime.Contracts.Enums;

public enum TripStatus
{
    Requested = 1,
    Assigned = 2,
    [System.Obsolete("Never assigned; retained for wire compatibility.")]
    DriverEnRoute = 3,
    InProgress = 4,
    Completed = 5,
    Cancelled = 6,
    [System.Obsolete("Never assigned; retained for wire compatibility.")]
    NoDriverAvailable = 7,
    Declined = 8
}
