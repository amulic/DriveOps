using DriveOps.Application.DTOs;
using DriveOps.Application.Exceptions;
using DriveOps.Application.Helpers;
using DriveOps.Application.Interfaces;
using DriveOps.Application.Mappings;
using DriveOps.Model.Entity;
using DriveOps.RealTime.Contracts.Enums;
using DriveOps.RealTime.Contracts.Events;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.Extensions.Logging;
using ModelEnums = DriveOps.Model.Enums;

namespace DriveOps.Application.Services
{
    public class TripService : ITripService
    {
        private readonly ITripRepository _tripRepository;
        private readonly ITripRouteRepository _tripRouteRepository;
        private readonly IDriverRepository _driverRepository;
        private readonly ICustomerRepository _customerRepository;
        private readonly IVehicleRepository _vehicleRepository;
        private readonly IVehicleServiceRecordRepository _vehicleServiceRecordRepository;
        private readonly IRoutingService _routingService;
        private readonly IUnitOfWork _unitOfWork;
        private readonly IEventPublisher _eventPublisher;
        private readonly IPaymentService _paymentService;
        private readonly IFareSettingsProvider _fareSettings;
        private readonly IValidator<CreateTripDto> _createTripValidator;
        private readonly IValidator<RateTripDto> _rateTripValidator;
        private readonly ILogger<TripService> _logger;

        public TripService(
            ITripRepository tripRepository,
            ITripRouteRepository tripRouteRepository,
            IDriverRepository driverRepository,
            ICustomerRepository customerRepository,
            IVehicleRepository vehicleRepository,
            IVehicleServiceRecordRepository vehicleServiceRecordRepository,
            IRoutingService routingService,
            IUnitOfWork unitOfWork,
            IEventPublisher eventPublisher,
            IPaymentService paymentService,
            IFareSettingsProvider fareSettings,
            IValidator<CreateTripDto> createTripValidator,
            IValidator<RateTripDto> rateTripValidator,
            ILogger<TripService> logger)
        {
            _tripRepository = tripRepository;
            _tripRouteRepository = tripRouteRepository;
            _driverRepository = driverRepository;
            _customerRepository = customerRepository;
            _vehicleRepository = vehicleRepository;
            _vehicleServiceRecordRepository = vehicleServiceRecordRepository;
            _routingService = routingService;
            _unitOfWork = unitOfWork;
            _eventPublisher = eventPublisher;
            _paymentService = paymentService;
            _fareSettings = fareSettings;
            _createTripValidator = createTripValidator;
            _rateTripValidator = rateTripValidator;
            _logger = logger;
        }

        public async Task<PaginatedResult<TripDto>> GetAllTripsAsync(int page = 1, int pageSize = 20)
        {
            var trips = await _tripRepository.GetAllTripsAsync(page, pageSize);
            var total = await _tripRepository.CountAllTripsAsync();
            return new PaginatedResult<TripDto>
            {
                Items = trips.Select(t => t.ToDto()).ToList(),
                TotalCount = total,
                Page = page,
                PageSize = pageSize
            };
        }

        public async Task<TripDto?> GetTripByIdAsync(Guid tripId)
        {
            var trip = await _tripRepository.GetWithDetailsAsync(tripId);
            return trip?.ToDto();
        }

        public async Task<PaginatedResult<TripDto>> GetTripsByCustomerAsync(Guid customerId, int page = 1, int pageSize = 20)
        {
            var trips = await _tripRepository.GetByCustomerIdAsync(customerId, page, pageSize);
            var total = await _tripRepository.CountByCustomerIdAsync(customerId);
            return new PaginatedResult<TripDto>
            {
                Items = trips.Select(t => t.ToDto()).ToList(),
                TotalCount = total,
                Page = page,
                PageSize = pageSize
            };
        }

        public async Task<PaginatedResult<TripDto>> GetTripsByDriverAsync(Guid driverId, int page = 1, int pageSize = 20)
        {
            var trips = await _tripRepository.GetByDriverIdAsync(driverId, page, pageSize);
            var total = await _tripRepository.CountByDriverIdAsync(driverId);
            return new PaginatedResult<TripDto>
            {
                Items = trips.Select(t => t.ToDto()).ToList(),
                TotalCount = total,
                Page = page,
                PageSize = pageSize
            };
        }

        public async Task<PaginatedResult<TripDto>> GetActiveTripsForDriverAsync(Guid driverId, int page = 1, int pageSize = 20)
        {
            var trips = await _tripRepository.GetActiveTripsByDriverIdAsync(driverId, page, pageSize);
            var total = await _tripRepository.CountActiveTripsByDriverIdAsync(driverId);
            return new PaginatedResult<TripDto>
            {
                Items = trips.Select(t => t.ToDto()).ToList(),
                TotalCount = total,
                Page = page,
                PageSize = pageSize
            };
        }

        public async Task<PaginatedResult<TripDto>> GetOpenTripsForDriverAsync(
            Guid driverId, int page = 1, int pageSize = 20)
        {
            var driver = await _driverRepository.GetByIdAsync(driverId)
                ?? throw new KeyNotFoundException($"Driver {driverId} not found.");
            var eligibility = await GetClaimEligibilityAsync(driver);
            var trips = await _tripRepository.GetOpenTripsAsync(page, pageSize);
            var total = await _tripRepository.CountOpenTripsAsync();
            return new PaginatedResult<TripDto>
            {
                Items = trips
                    .Select(t => t.ToDto() with
                    {
                        CanClaim = eligibility.CanClaim,
                        ClaimBlockedReason = eligibility.Reason
                    })
                    .ToList(),
                TotalCount = total,
                Page = page,
                PageSize = pageSize
            };
        }

        public async Task<TripDto> RequestTripAsync(CreateTripDto dto)
        {
            // Apply the defined input rules before any route calculation or write.
            await _createTripValidator.ValidateAndThrowAsync(dto);

            // Single-active-trip rule: a customer with a live trip (Requested →
            // InProgress) cannot request another until it reaches a terminal state.
            var activeTrips = await _tripRepository.GetActiveTripsByCustomerIdAsync(dto.CustomerId);
            if (activeTrips.Any())
                throw new ActiveTripExistsException(
                    $"Customer {dto.CustomerId} already has an active trip. Cancel it before requesting a new one.");

            // Only cash and card are supported. Digital wallet has no actual charge
            // flow yet, so it must never be accepted (and never booked as paid).
            if (dto.PaymentMethod == ModelEnums.PaymentMethod.DigitalWallet)
                throw new TripRequestValidationException(
                    "digital_wallet_unsupported",
                    "Digital wallet is not available. Choose cash or card.");

            // Card trips need a saved card at request time — the charge at completion is off-session.
            if (dto.PaymentMethod is ModelEnums.PaymentMethod.CreditCard or ModelEnums.PaymentMethod.DebitCard
                && !await _paymentService.CustomerHasSavedCardAsync(dto.CustomerId))
                throw new TripRequestValidationException(
                    "card_required",
                    "Add a card (Profile → Payment methods) before requesting a card trip.");

            var estimate = await _routingService.GetTripEstimateAsync(
                dto.PickupLatitude, dto.PickupLongitude,
                dto.DropoffLatitude, dto.DropoffLongitude,
                (DriveOps.RealTime.Contracts.Enums.TripType)(int)dto.TripType);

            var trip = dto.ToEntity();
            trip.EstimatedDistance = (decimal)estimate.DistanceKm;
            trip.EstimatedDuration = estimate.DurationMinutes;
            trip.EstimatedFare = estimate.EstimatedFare;

            await _tripRepository.AddAsync(trip);
            await _unitOfWork.SaveChangesAsync();

            // A future reservation must not be broadcast as an immediate open trip.
            // It becomes visible through the open-trips feed once its time is due.
            if (trip.ScheduledAt == null || trip.ScheduledAt <= DateTime.UtcNow)
            {
                var customer = await _customerRepository.GetByIdAsync(trip.CustomerId);
                await _eventPublisher.PublishAsync("driveops.trips", "trip.requested",
                    new TripRequestedEvent(
                        trip.Id, trip.CustomerId,
                        (TripStatus)trip.TripStatus,
                        (TripType)trip.TripType,
                        dto.PickupLatitude, dto.PickupLongitude, dto.PickupAddress ?? "",
                        dto.DropoffLatitude, dto.DropoffLongitude, dto.DropoffAddress ?? "",
                        trip.EstimatedFare, trip.EstimatedDuration, trip.RequestedAt ?? DateTime.UtcNow,
                        customer?.KeycloakId));
            }

            return trip.ToDto();
        }

        public Task<TripDto> AssignDriverAsync(Guid tripId, Guid driverId, Guid vehicleId)
            => AssignDriverCoreAsync(tripId, driverId, vehicleId, bindVehicleToDriver: false);

        private async Task<TripDto> AssignDriverCoreAsync(
            Guid tripId, Guid driverId, Guid vehicleId, bool bindVehicleToDriver)
        {
            var trip = await _tripRepository.GetByIdAsync(tripId)
                ?? throw new KeyNotFoundException($"Trip {tripId} not found.");

            if (trip.TripStatus != ModelEnums.TripStatus.Requested)
                throw new InvalidOperationException("Trip is not in a requestable state.");

            var driver = await _driverRepository.GetByIdAsync(driverId)
                ?? throw new KeyNotFoundException($"Driver {driverId} not found.");

            var vehicle = await _vehicleRepository.GetByIdAsync(vehicleId)
                ?? throw new KeyNotFoundException($"Vehicle {vehicleId} not found.");

            // Apply the same availability rules used when selecting a driver/vehicle:
            // the driver must be online and active, the vehicle must be available and
            // must not belong to another driver or already be on an active trip.
            if (driver.IsOnline != true || driver.Status != ModelEnums.DriverStatus.Active)
                throw new TripAssignmentException(
                    $"Driver {driver.FirstName} {driver.LastName} is not available (must be active and online).");

            if (await _tripRepository.HasActiveTripForDriverAsync(driverId, tripId))
                throw new TripAssignmentException(
                    $"Driver {driver.FirstName} {driver.LastName} is already on an active trip.");

            if (vehicle.Status != ModelEnums.VehicleStatus.Available)
                throw new TripAssignmentException(
                    $"Vehicle {vehicle.LicensePlate} is not available (current status: {vehicle.Status}).");

            if (vehicle.AssignedDriverId.HasValue && vehicle.AssignedDriverId.Value != driverId)
                throw new TripAssignmentException(
                    $"Vehicle {vehicle.LicensePlate} is assigned to another driver.");

            if (await _tripRepository.HasActiveTripForVehicleAsync(vehicleId, tripId))
                throw new TripAssignmentException(
                    $"Vehicle {vehicle.LicensePlate} is already on an active trip.");

            await _unitOfWork.ExecuteInTransactionAsync(async () =>
            {
                trip.DriverId = driverId;
                trip.VehicleId = vehicleId;
                trip.TripStatus = ModelEnums.TripStatus.Assigned;
                trip.AssignedAt = DateTime.UtcNow;
                trip.UpdatedAt = DateTime.UtcNow;

                driver.Status = ModelEnums.DriverStatus.OnTrip;
                driver.UpdatedAt = DateTime.UtcNow;

                vehicle.Status = ModelEnums.VehicleStatus.InUse;
                if (bindVehicleToDriver && vehicle.AssignedDriverId == null)
                    vehicle.AssignedDriverId = driverId;
                vehicle.UpdatedAt = DateTime.UtcNow;

                await _unitOfWork.SaveChangesAsync();
            });

            var result = await _tripRepository.GetWithDetailsAsync(tripId);
            var customer = await _customerRepository.GetByIdAsync(trip.CustomerId);
            var driverDisplayName = $"{driver.FirstName} {driver.LastName}".Trim();

            await _eventPublisher.PublishAsync("driveops.trips", "trip.assigned",
                new TripAssignedEvent(
                    tripId, trip.CustomerId, driverId, vehicleId,
                    driverDisplayName,
                    driver.CurrentLatitude ?? 0, driver.CurrentLongitude ?? 0,
                    trip.AssignedAt ?? DateTime.UtcNow,
                    customer?.KeycloakId,
                    driver.KeycloakId));

            return result!.ToDto();
        }

        public async Task<TripDto> ClaimTripAsync(Guid tripId, Guid driverId)
        {
            var trip = await _tripRepository.GetByIdAsync(tripId)
                ?? throw new KeyNotFoundException($"Trip {tripId} not found.");

            if (trip.TripStatus != ModelEnums.TripStatus.Requested)
                throw new InvalidOperationException(
                    "This trip is no longer available. Refresh the list and try another trip.");

            var driver = await _driverRepository.GetByIdAsync(driverId)
                ?? throw new KeyNotFoundException($"Driver {driverId} not found.");

            var eligibility = await GetClaimEligibilityAsync(driver);
            if (!eligibility.CanClaim || eligibility.Vehicle == null)
                throw new TripAssignmentException(
                    eligibility.Reason ?? "You cannot claim this trip right now.");

            // Drivers without any assigned vehicle may take an unassigned spare;
            // the claim binds that spare to the driver inside the assignment transaction.
            return await AssignDriverCoreAsync(
                tripId, driverId, eligibility.Vehicle.Id, eligibility.BindVehicle);
        }

        private async Task<ClaimEligibility> GetClaimEligibilityAsync(Driver driver)
        {
            if (driver.Status != ModelEnums.DriverStatus.Active)
                return new(false, "Your driver account is not active.", null, false);

            if (driver.IsOnline != true)
                return new(false, "Go online to claim trips.", null, false);

            if (await _tripRepository.HasActiveTripForDriverAsync(driver.Id))
                return new(false,
                    "You already have an active trip. Complete it before claiming another.", null, false);

            var assignedAvailable = await _vehicleRepository.GetAssignedAvailableVehicleAsync(driver.Id);
            if (assignedAvailable != null)
                return new(true, null, assignedAvailable, false);

            var assignedVehicles = (await _vehicleRepository.GetByDriverIdAsync(driver.Id)).ToList();
            if (assignedVehicles.Count > 0)
            {
                var vehicle = assignedVehicles.OrderBy(v => v.LicensePlate).First();
                return new(false,
                    $"Your assigned vehicle {vehicle.LicensePlate} is currently {DescribeVehicleStatus(vehicle.Status)}.",
                    null, false);
            }

            var spare = await _vehicleRepository.GetUnassignedAvailableVehicleAsync();
            if (spare != null)
                return new(true, null, spare, true);

            return new(false, "No vehicle is assigned to you. Ask a dispatcher to assign one.", null, false);
        }

        private static string DescribeVehicleStatus(ModelEnums.VehicleStatus? status) => status switch
        {
            ModelEnums.VehicleStatus.InUse => "in use",
            ModelEnums.VehicleStatus.Maintenance => "in maintenance",
            ModelEnums.VehicleStatus.Retired => "retired",
            _ => "unavailable"
        };

        private sealed record ClaimEligibility(
            bool CanClaim, string? Reason, Vehicle? Vehicle, bool BindVehicle);

        public async Task<TripDto> StartTripAsync(Guid tripId)
        {
            var trip = await _tripRepository.GetByIdAsync(tripId)
                ?? throw new KeyNotFoundException($"Trip {tripId} not found.");

            if (trip.TripStatus != ModelEnums.TripStatus.Assigned)
                throw new InvalidOperationException("Trip cannot be started in its current state.");

            trip.TripStatus = ModelEnums.TripStatus.InProgress;
            trip.PickupTime = DateTime.UtcNow;
            trip.UpdatedAt = DateTime.UtcNow;

            await _tripRepository.UpdateAsync(trip);
            await _unitOfWork.SaveChangesAsync();

            var result = await _tripRepository.GetWithDetailsAsync(tripId);
            var customer = await _customerRepository.GetByIdAsync(trip.CustomerId);
            var driver = await _driverRepository.GetByIdAsync(trip.DriverId!.Value);

            await _eventPublisher.PublishAsync("driveops.trips", "trip.started",
                new TripStartedEvent(
                    tripId, trip.CustomerId, trip.DriverId!.Value, trip.PickupTime!.Value,
                    customer?.KeycloakId,
                    driver?.KeycloakId));

            return result!.ToDto();
        }

        public async Task<TripDto> CompleteTripAsync(
            Guid tripId, decimal actualDistance, ModelEnums.DistanceSource distanceSource)
        {
            var trip = await _tripRepository.GetByIdAsync(tripId)
                ?? throw new KeyNotFoundException($"Trip {tripId} not found.");

            if (trip.TripStatus != ModelEnums.TripStatus.InProgress)
                throw new InvalidOperationException("Trip is not in progress.");

            // The client reports the distance it accumulated while driving; reject
            // obviously invalid values before anything (trip status, mileage, fare)
            // is written. A trip can never be zero-length, and an implausible
            // distance (far beyond the routed estimate) is a bad input, not a fare.
            if (actualDistance <= 0m)
                throw new ValidationException(new[]
                {
                    new ValidationFailure(nameof(actualDistance),
                        "Traveled distance must be greater than zero.")
                });

            const decimal maxAbsoluteDistanceKm = 1000m;
            if (actualDistance > maxAbsoluteDistanceKm)
                throw new ValidationException(new[]
                {
                    new ValidationFailure(nameof(actualDistance),
                        $"Traveled distance {actualDistance:0.##} km is not plausible for a single trip.")
                });

            if (trip.EstimatedDistance is > 0m
                && actualDistance > trip.EstimatedDistance.Value * 3m + 5m)
                throw new ValidationException(new[]
                {
                    new ValidationFailure(nameof(actualDistance),
                        "Traveled distance is implausible for the planned route.")
                });

            if (!Enum.IsDefined(typeof(ModelEnums.DistanceSource), distanceSource))
                throw new ValidationException(new[]
                {
                    new ValidationFailure(nameof(distanceSource), "Unknown distance source.")
                });

            // Compare a GPS-reported distance against the route recorded in the
            // database while the trip was in progress. Estimated distances are
            // only acceptable when no usable route points were recorded.
            var routePoints = (await _tripRouteRepository.GetAllByTripIdAsync(tripId)).ToList();
            var recordedRouteDistanceKm = GeoHelper.RouteDistanceKm(routePoints);
            var hasUsableRoute = routePoints.Count >= 2 && recordedRouteDistanceKm > 0m;

            if (hasUsableRoute)
            {
                if (distanceSource == ModelEnums.DistanceSource.Estimated)
                    throw new ValidationException(new[]
                    {
                        new ValidationFailure(nameof(distanceSource),
                            "A GPS distance is required because a route was recorded for this trip.")
                    });

                var toleranceKm = Math.Max(0.5m, recordedRouteDistanceKm * 0.25m);
                if (Math.Abs(actualDistance - recordedRouteDistanceKm) > toleranceKm)
                    throw new ValidationException(new[]
                    {
                        new ValidationFailure(nameof(actualDistance),
                            $"Traveled distance {actualDistance:0.##} km does not match the recorded route ({recordedRouteDistanceKm:0.##} km).")
                    });
            }

            var vehicleForMileage = trip.VehicleId.HasValue
                ? await _vehicleRepository.GetByIdAsync(trip.VehicleId.Value)
                : null;
            var latestServiceRecord = vehicleForMileage != null
                ? await _vehicleServiceRecordRepository.GetLatestByVehicleIdAsync(vehicleForMileage.Id)
                : null;
            var mileageDueBefore = vehicleForMileage != null
                && VehicleReminderHelper.IsMileageServiceDue(vehicleForMileage, latestServiceRecord);

            var fareOptions = await _fareSettings.GetAsync();

            await _unitOfWork.ExecuteInTransactionAsync(async () =>
            {
                trip.TripStatus = ModelEnums.TripStatus.Completed;
                trip.DropoffTime = DateTime.UtcNow;
                trip.ActualDistance = actualDistance;
                trip.ActualDistanceSource = distanceSource;
                trip.ActualDuration = trip.PickupTime.HasValue
                    ? (int)(DateTime.UtcNow - trip.PickupTime.Value).TotalMinutes
                    : null;
                trip.ActualFare = FareCalculator.Calculate(
                    actualDistance,
                    trip.ActualDuration ?? trip.EstimatedDuration ?? 0,
                    (DriveOps.RealTime.Contracts.Enums.TripType)(int)trip.TripType,
                    fareOptions);
                // Cash is collected by the driver → settled immediately. Electronic
                // methods stay Pending until the charge is confirmed (or the retry
                // webhook finalizes them). Digital wallet has no charge flow at all.
                trip.PaymentStatus = trip.PaymentMethod switch
                {
                    null or ModelEnums.PaymentMethod.Cash => ModelEnums.PaymentStatus.Completed,
                    ModelEnums.PaymentMethod.DigitalWallet => ModelEnums.PaymentStatus.Failed,
                    _ => ModelEnums.PaymentStatus.Pending
                };
                trip.UpdatedAt = DateTime.UtcNow;

                if (trip.DriverId.HasValue)
                {
                    var driver = await _driverRepository.GetByIdAsync(trip.DriverId.Value);
                    if (driver != null)
                    {
                        driver.Status = ModelEnums.DriverStatus.Active;
                        driver.TotalTrips = (driver.TotalTrips ?? 0) + 1;
                        driver.TotalRevenue = (driver.TotalRevenue ?? 0) + (trip.ActualFare ?? 0);
                        driver.UpdatedAt = DateTime.UtcNow;
                    }
                }

                var customerForStats = await _customerRepository.GetByIdAsync(trip.CustomerId);
                if (customerForStats != null)
                {
                    customerForStats.TotalTrips = (customerForStats.TotalTrips ?? 0) + 1;
                    customerForStats.UpdatedAt = DateTime.UtcNow;
                }

                if (vehicleForMileage != null)
                {
                    // Keep the full trip distance (km) — no integer truncation.
                    vehicleForMileage.Mileage = (vehicleForMileage.Mileage ?? 0m) + actualDistance;
                    // A trip ends, but the vehicle stays assigned to the driver; only
                    // the transient "in use" state is cleared.
                    if (vehicleForMileage.Status == ModelEnums.VehicleStatus.InUse)
                        vehicleForMileage.Status = ModelEnums.VehicleStatus.Available;
                    vehicleForMileage.UpdatedAt = DateTime.UtcNow;
                }

                await _unitOfWork.SaveChangesAsync();
            });

            // Charge the saved card for card trips. Runs after the completion transaction commits —
            // a failed charge never rolls back a completed trip; it marks the payment Failed instead.
            // Any unexpected post-commit failure is logged, never surfaced as a 500 for an
            // operation that has already been committed.
            try
            {
                await _paymentService.ChargeCompletedTripAsync(tripId);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Post-commit card charge failed for completed trip {TripId}", tripId);
            }

            if (vehicleForMileage != null)
            {
                try
                {
                    await _eventPublisher.PublishAsync("driveops.fleet", "vehicle.status.changed",
                        new VehicleStatusChangedEvent(
                            vehicleForMileage.Id, vehicleForMileage.LicensePlate,
                            vehicleForMileage.Make, vehicleForMileage.Model,
                            vehicleForMileage.Status?.ToString() ?? "Unknown",
                            vehicleForMileage.UpdatedAt ?? DateTime.UtcNow));

                    var mileageDueAfter = VehicleReminderHelper.IsMileageServiceDue(
                        vehicleForMileage, latestServiceRecord);
                    if (!mileageDueBefore && mileageDueAfter)
                    {
                        await _eventPublisher.PublishAsync("driveops.fleet", "vehicle.service.due",
                            new VehicleServiceDueEvent(
                                vehicleForMileage.Id, vehicleForMileage.LicensePlate,
                                $"More than {VehicleReminderHelper.MileageServiceIntervalKm:0} km since the last service.",
                                null, DateTime.UtcNow));
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to publish vehicle updates for completed trip {TripId}", tripId);
                }
            }

            var result = await _tripRepository.GetWithDetailsAsync(tripId);
            var customer = await _customerRepository.GetByIdAsync(trip.CustomerId);
            var driver = trip.DriverId.HasValue
                ? await _driverRepository.GetByIdAsync(trip.DriverId.Value)
                : null;

            try
            {
                await _eventPublisher.PublishAsync("driveops.trips", "trip.completed",
                    new TripCompletedEvent(
                        tripId, trip.CustomerId, trip.DriverId!.Value,
                        actualDistance, trip.ActualFare ?? 0, trip.DropoffTime ?? DateTime.UtcNow,
                        customer?.KeycloakId, driver?.KeycloakId));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to publish trip.completed for trip {TripId}", tripId);
            }

            return result!.ToDto();
        }

        public async Task<TripDto> CancelTripAsync(Guid tripId, string? reason, bool allowInProgress = false)
        {
            var trip = await _tripRepository.GetByIdAsync(tripId)
                ?? throw new KeyNotFoundException($"Trip {tripId} not found.");

            if (trip.TripStatus == ModelEnums.TripStatus.Completed || trip.TripStatus == ModelEnums.TripStatus.Cancelled)
                throw new InvalidOperationException("Trip cannot be cancelled in its current state.");

            // Customers may only cancel before the ride starts (mirrors the mobile
            // UI). A started trip can only be interrupted by management.
            if (trip.TripStatus == ModelEnums.TripStatus.InProgress && !allowInProgress)
                throw new TripRequestValidationException(
                    "trip_started",
                    "This trip has already started and can no longer be cancelled by the customer.");

            await _unitOfWork.ExecuteInTransactionAsync(async () =>
            {
                trip.TripStatus = ModelEnums.TripStatus.Cancelled;
                trip.CancellationReason = reason;
                trip.UpdatedAt = DateTime.UtcNow;

                if (trip.DriverId.HasValue)
                {
                    var driver = await _driverRepository.GetByIdAsync(trip.DriverId.Value);
                    if (driver != null)
                    {
                        driver.Status = ModelEnums.DriverStatus.Active;
                        driver.UpdatedAt = DateTime.UtcNow;
                    }
                }

                if (trip.VehicleId.HasValue)
                {
                    var vehicle = await _vehicleRepository.GetByIdAsync(trip.VehicleId.Value);
                    if (vehicle != null)
                    {
                        // Only clear the transient in-use state; never clobber
                        // maintenance/retired or the permanent driver assignment.
                        if (vehicle.Status == ModelEnums.VehicleStatus.InUse)
                            vehicle.Status = ModelEnums.VehicleStatus.Available;
                        vehicle.UpdatedAt = DateTime.UtcNow;
                    }
                }

                await _unitOfWork.SaveChangesAsync();
            });

            var result = await _tripRepository.GetWithDetailsAsync(tripId);
            var customer = await _customerRepository.GetByIdAsync(trip.CustomerId);

            await _eventPublisher.PublishAsync("driveops.trips", "trip.cancelled",
                new TripCancelledEvent(
                    tripId, trip.CustomerId, trip.DriverId, reason, DateTime.UtcNow,
                    customer?.KeycloakId));

            return result!.ToDto();
        }

        public async Task<TripDto> DeclineTripAsync(Guid tripId, Guid driverId, string? reason)
        {
            var trip = await _tripRepository.GetByIdAsync(tripId)
                ?? throw new KeyNotFoundException($"Trip {tripId} not found.");

            if (trip.TripStatus != ModelEnums.TripStatus.Assigned)
                throw new InvalidOperationException("Only an assigned trip can be declined.");

            if (trip.DriverId != driverId)
                throw new InvalidOperationException("Trip is not assigned to this driver.");

            await _unitOfWork.ExecuteInTransactionAsync(async () =>
            {
                // Keep DriverId/VehicleId on the trip so declines stay countable per driver.
                trip.TripStatus = ModelEnums.TripStatus.Declined;
                trip.CancellationReason = reason;
                trip.UpdatedAt = DateTime.UtcNow;

                var driver = await _driverRepository.GetByIdAsync(driverId);
                if (driver != null)
                {
                    driver.Status = ModelEnums.DriverStatus.Active;
                    driver.UpdatedAt = DateTime.UtcNow;
                }

                if (trip.VehicleId.HasValue)
                {
                    var vehicle = await _vehicleRepository.GetByIdAsync(trip.VehicleId.Value);
                    if (vehicle != null)
                    {
                        if (vehicle.Status == ModelEnums.VehicleStatus.InUse)
                            vehicle.Status = ModelEnums.VehicleStatus.Available;
                        vehicle.UpdatedAt = DateTime.UtcNow;
                    }
                }

                await _unitOfWork.SaveChangesAsync();
              });

              var result = await _tripRepository.GetWithDetailsAsync(tripId);
              var customer = await _customerRepository.GetByIdAsync(trip.CustomerId);
              var driver = await _driverRepository.GetByIdAsync(driverId);

              await _eventPublisher.PublishAsync("driveops.trips", "trip.declined",
                  new TripDeclinedEvent(
                      tripId, trip.CustomerId, trip.DriverId, reason, DateTime.UtcNow,
                      customer?.KeycloakId, driver?.KeycloakId));

              return result!.ToDto();
          }

          public async Task<TripDto> RateTripAsync(RateTripDto dto)
        {
            var trip = await _tripRepository.GetByIdAsync(dto.TripId)
                ?? throw new KeyNotFoundException($"Trip {dto.TripId} not found.");

            if (trip.TripStatus != ModelEnums.TripStatus.Completed)
                throw new InvalidOperationException("Only completed trips can be rated.");

            await _rateTripValidator.ValidateAndThrowAsync(dto);

            if (dto.IsCustomerRating)
            {
                trip.CustomerRating = dto.Rating;
                trip.CustomerFeedback = dto.Feedback;

                if (trip.DriverId.HasValue)
                {
                    await RecalculateDriverRatingAsync(
                        trip.DriverId.Value, trip.Id, dto.Rating);
                }
            }
            else
            {
                trip.DriverRating = dto.Rating;
                trip.DriverFeedback = dto.Feedback;
            }

            trip.UpdatedAt = DateTime.UtcNow;
            await _tripRepository.UpdateAsync(trip);
            await _unitOfWork.SaveChangesAsync();

            var result = await _tripRepository.GetWithDetailsAsync(dto.TripId);
            return result!.ToDto();
        }

        private async Task RecalculateDriverRatingAsync(Guid driverId, Guid currentTripId, int newRating)
        {
            var driver = await _driverRepository.GetByIdAsync(driverId);
            if (driver == null)
                return;

            // Exclude the trip being rated so an edited rating replaces the old value
            // instead of being counted twice.
            var ratings = await _tripRepository
                .GetCompletedCustomerRatingsByDriverIdAsync(driverId, currentTripId);
            ratings.Add(newRating);

            driver.Rating = Math.Round(
                (decimal)ratings.Average(), 2, MidpointRounding.AwayFromZero);
            driver.UpdatedAt = DateTime.UtcNow;

            await _driverRepository.UpdateAsync(driver);
        }

        public async Task<TripEstimateDto> GetTripEstimateAsync(
            decimal pickupLat, decimal pickupLon,
            decimal dropoffLat, decimal dropoffLon,
            TripType tripType)
        {
            return await _routingService.GetTripEstimateAsync(
                pickupLat, pickupLon,
                dropoffLat, dropoffLon,
                (DriveOps.RealTime.Contracts.Enums.TripType)(int)tripType);
        }

        public async Task<PaginatedResult<RoutePointDto>> GetTripRouteAsync(Guid tripId, int page = 1, int pageSize = 500)
        {
            var routePoints = await _tripRouteRepository.GetByTripIdAsync(tripId, page, pageSize);
            var total = await _tripRouteRepository.CountByTripIdAsync(tripId);
            return new PaginatedResult<RoutePointDto>
            {
                Items = routePoints.Select(r => r.ToDto()).ToList(),
                TotalCount = total,
                Page = page,
                PageSize = pageSize
            };
        }

        public async Task AddRoutePointsAsync(Guid tripId, IEnumerable<RoutePointDto> points)
        {
            var trip = await _tripRepository.GetByIdAsync(tripId)
                ?? throw new KeyNotFoundException($"Trip {tripId} not found.");

            // Breadcrumbs are only meaningful for a ride that has actually run.
            if (trip.TripStatus != ModelEnums.TripStatus.InProgress
                && trip.TripStatus != ModelEnums.TripStatus.Completed)
                throw new ValidationException(new[]
                {
                    new ValidationFailure("tripStatus",
                        "Route points can only be recorded for an in-progress or completed trip.")
                });

            var pointList = points.ToList();
            if (pointList.Count == 0)
                return;

            // Reject malformed coordinates before they reach the route history (and
            // before the *client-supplied* timestamps fan out as live route events).
            var invalidPoint = pointList.FirstOrDefault(p =>
                p.Latitude is < -90m or > 90m || p.Longitude is < -180m or > 180m);
            if (invalidPoint != null)
                throw new ValidationException(new[]
                {
                    new ValidationFailure("points",
                        $"Invalid coordinate ({invalidPoint.Latitude}, {invalidPoint.Longitude}).")
                });

            var routePoints = pointList.Select(p => new TripRoute
            {
                Id = Guid.NewGuid(),
                TripId = tripId,
                Latitude = p.Latitude,
                Longitude = p.Longitude,
                Timestamp = p.Timestamp ?? DateTime.UtcNow
            });

            await _tripRouteRepository.AddBatchAsync(routePoints);
            await _unitOfWork.SaveChangesAsync();

            await _eventPublisher.PublishAsync("driveops.location", "trip.route",
                new TripRouteUpdatedEvent(tripId,
                    pointList.Select(p => new RoutePointEvent(p.Latitude, p.Longitude, p.Timestamp ?? DateTime.UtcNow))));
        }
    }
}
