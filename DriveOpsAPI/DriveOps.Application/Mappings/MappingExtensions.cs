using DriveOps.Application.DTOs;
using DriveOps.Model.Entity;
using DriveOps.Model.Enums;

namespace DriveOps.Application.Mappings
{
    public static class MappingExtensions
    {
        // ── Driver ──
        public static DriverDto ToDto(this Driver driver) => new()
        {
            Id = driver.Id,
            KeycloakId = driver.KeycloakId,
            DriverName = $"{driver.FirstName} {driver.LastName}",
            FirstName = driver.FirstName,
            LastName = driver.LastName,
            Email = driver.Email,
            PhoneNumber = driver.PhoneNumber,
            LicenseNumber = driver.LicenseNumber,
            LicenseExpiryDate = driver.LicenseExpiryDate,
            EmergencyContactName = driver.EmergencyContactName,
            EmergencyContactPhone = driver.EmergencyContactPhone,
            Status = driver.Status,
            Rating = driver.Rating,
            TotalTrips = driver.TotalTrips,
            TotalRevenue = driver.TotalRevenue,
            IsOnline = driver.IsOnline,
            CurrentLatitude = driver.CurrentLatitude,
            CurrentLongitude = driver.CurrentLongitude,
            ProfileImageUrl = driver.ProfileImageUrl,
            LastLocationUpdate = driver.LastLocationUpdate,
            CreatedAt = driver.CreatedAt
        };

        public static Driver ToEntity(this CreateDriverDto dto) => new()
        {
            Id = Guid.NewGuid(),
            KeycloakId = dto.KeycloakId,
            FirstName = dto.FirstName,
            LastName = dto.LastName,
            Email = dto.Email,
            PhoneNumber = dto.PhoneNumber,
            LicenseNumber = dto.LicenseNumber,
            LicenseExpiryDate = dto.LicenseExpiryDate,
            EmergencyContactName = dto.EmergencyContactName,
            EmergencyContactPhone = dto.EmergencyContactPhone,
            Status = DriverStatus.Pending,
            IsOnline = false,
            Rating = 5.00m,
            TotalTrips = 0,
            TotalRevenue = 0m,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };

        // ── Customer ──
        public static CustomerDto ToDto(this Customer customer) => new()
        {
            Id = customer.Id,
            KeycloakId = customer.KeycloakId,
            Name = customer.Name,
            PhoneNumber = customer.PhoneNumber,
            Email = customer.Email,
            Rating = customer.Rating,
            TotalTrips = customer.TotalTrips,
            PreferredPaymentMethod = customer.PreferredPaymentMethod,
            CreatedAt = customer.CreatedAt
        };

        public static Customer ToEntity(this CreateCustomerDto dto) => new()
        {
            Id = Guid.NewGuid(),
            KeycloakId = dto.KeycloakId,
            Name = dto.Name,
            PhoneNumber = dto.PhoneNumber,
            Email = dto.Email,
            PreferredPaymentMethod = dto.PreferredPaymentMethod,
            Rating = 5.00m,
            TotalTrips = 0,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };

        // ── Vehicle ──
        public static VehicleDto ToDto(this Vehicle vehicle) => new()
        {
            Id = vehicle.Id,
            LicensePlate = vehicle.LicensePlate,
            Make = vehicle.Make,
            Model = vehicle.Model,
            Year = vehicle.Year,
            Color = vehicle.Color,
            Vin = vehicle.Vin,
            InsurancePolicyNumber = vehicle.InsurancePolicyNumber,
            InsuranceExpiryDate = vehicle.InsuranceExpiryDate,
            RegistrationExpiryDate = vehicle.RegistrationExpiryDate,
            Status = vehicle.Status,
            Mileage = vehicle.Mileage,
            FuelType = vehicle.FuelType,
            SeatingCapacity = vehicle.SeatingCapacity,
            AssignedDriverId = vehicle.AssignedDriverId,
            AssignedDriverName = vehicle.AssignedDriver != null
                ? $"{vehicle.AssignedDriver.FirstName} {vehicle.AssignedDriver.LastName}"
                : null,
            PhotoUrl = vehicle.PhotoUrl,
            InternalName = vehicle.InternalName,
            LastServiceDate = vehicle.LastServiceDate,
            CreatedAt = vehicle.CreatedAt
        };

        public static Vehicle ToEntity(this CreateVehicleDto dto) => new()
        {
            Id = Guid.NewGuid(),
            LicensePlate = dto.LicensePlate,
            Make = dto.Make,
            Model = dto.Model,
            Year = dto.Year,
            Color = dto.Color,
            Vin = dto.Vin,
            InsurancePolicyNumber = dto.InsurancePolicyNumber,
            InsuranceExpiryDate = dto.InsuranceExpiryDate,
            RegistrationExpiryDate = dto.RegistrationExpiryDate,
            FuelType = dto.FuelType,
            SeatingCapacity = dto.SeatingCapacity ?? 4,
            PhotoUrl = dto.PhotoUrl,
            InternalName = dto.InternalName,
            LastServiceDate = dto.LastServiceDate,
            Status = VehicleStatus.Available,
            Mileage = 0m,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };

        public static VehicleServiceRecordDto ToDto(this VehicleServiceRecord record) => new()
        {
            Id = record.Id,
            VehicleId = record.VehicleId,
            ServiceDate = record.ServiceDate,
            ServiceType = record.ServiceType,
            Description = record.Description,
            PerformedBy = record.PerformedBy,
            OdometerKm = record.OdometerKm,
            Cost = record.Cost,
            CreatedAt = record.CreatedAt
        };

        // ── Trip ──
        public static TripDto ToDto(this Trip trip) => new()
        {
            Id = trip.Id,
            CustomerId = trip.CustomerId,
            CustomerName = trip.Customer?.Name,
            DriverId = trip.DriverId,
            DriverName = trip.Driver != null
                ? $"{trip.Driver.FirstName} {trip.Driver.LastName}"
                : null,
            VehicleId = trip.VehicleId,
            VehiclePlate = trip.Vehicle?.LicensePlate,
            TripStatus = trip.TripStatus,
            TripType = trip.TripType,
            PickupLatitude = trip.PickupLatitude,
            PickupLongitude = trip.PickupLongitude,
            PickupAddress = trip.PickupAddress,
            DropoffLatitude = trip.DropoffLatitude,
            DropoffLongitude = trip.DropoffLongitude,
            DropoffAddress = trip.DropoffAddress,
            RequestedAt = trip.RequestedAt,
            ScheduledAt = trip.ScheduledAt,
            PickupTime = trip.PickupTime,
            DropoffTime = trip.DropoffTime,
            EstimatedDistance = trip.EstimatedDistance,
            ActualDistance = trip.ActualDistance,
            ActualDistanceSource = trip.ActualDistanceSource,
            EstimatedDuration = trip.EstimatedDuration,
            ActualDuration = trip.ActualDuration,
            EstimatedFare = trip.EstimatedFare,
            ActualFare = trip.ActualFare,
            PaymentMethod = trip.PaymentMethod,
            PaymentStatus = trip.PaymentStatus,
            CustomerRating = trip.CustomerRating,
            DriverRating = trip.DriverRating,
            CancellationReason = trip.CancellationReason,
            CreatedAt = trip.CreatedAt
        };

        public static Trip ToEntity(this CreateTripDto dto) => new()
        {
            Id = Guid.NewGuid(),
            CustomerId = dto.CustomerId,
            TripType = dto.TripType,
            TripStatus = TripStatus.Requested,
            PickupLatitude = dto.PickupLatitude,
            PickupLongitude = dto.PickupLongitude,
            PickupAddress = dto.PickupAddress,
            DropoffLatitude = dto.DropoffLatitude,
            DropoffLongitude = dto.DropoffLongitude,
            DropoffAddress = dto.DropoffAddress,
            PaymentMethod = dto.PaymentMethod,
            SpecialInstructions = dto.SpecialInstructions,
            ScheduledAt = dto.ScheduledAt,
            PaymentStatus = PaymentStatus.Pending,
            RequestedAt = DateTime.UtcNow,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };

        // ── TripRoute ──
        public static RoutePointDto ToDto(this TripRoute routePoint) => new()
        {
            Latitude = routePoint.Latitude,
            Longitude = routePoint.Longitude,
            Timestamp = routePoint.Timestamp
        };

        // ── VehicleDefectReport ──
        public static VehicleDefectReportDto ToDto(this VehicleDefectReport report) => new()
        {
            Id = report.Id,
            VehicleId = report.VehicleId,
            VehicleLicensePlate = report.Vehicle?.LicensePlate,
            VehicleInternalName = report.Vehicle?.InternalName,
            DriverId = report.DriverId,
            DriverName = report.Driver != null
                ? $"{report.Driver.FirstName} {report.Driver.LastName}"
                : null,
            Title = report.Title,
            Description = report.Description,
            Severity = report.Severity,
            Status = report.Status,
            ReportedAt = report.ReportedAt,
            ResolvedAt = report.ResolvedAt,
            ResolutionNotes = report.ResolutionNotes
        };
    }
}
