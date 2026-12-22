import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:driveops_management/features/reports/presentation/providers/reports_providers.dart';
import 'package:driveops_management/shared/models/trip.dart';
import 'package:driveops_management/shared/models/vehicle.dart';

Trip _trip({
  String id = 'trip',
  TripStatus status = TripStatus.completed,
  PaymentStatus? paymentStatus = PaymentStatus.completed,
  double? actualFare,
  double? estimatedFare,
  DateTime? requestedAt,
  String? vehicleId = 'vehicle-1',
  String? vehiclePlate = 'ABC-123',
  double? actualDistance,
  int? actualDuration,
  DateTime? pickupTime,
  DateTime? dropoffTime,
}) {
  final requested = requestedAt ?? DateTime(2026, 1, 10, 12);
  return Trip(
    id: id,
    customerId: 'customer-1',
    driverId: 'driver-1',
    vehicleId: vehicleId,
    vehiclePlate: vehiclePlate,
    tripStatus: status,
    tripType: TripType.standard,
    pickupLatitude: 43.34,
    pickupLongitude: 17.81,
    pickupAddress: 'Pickup',
    dropoffLatitude: 43.35,
    dropoffLongitude: 17.82,
    dropoffAddress: 'Dropoff',
    requestedAt: requested,
    pickupTime: pickupTime ?? requested,
    dropoffTime: dropoffTime ?? requested.add(const Duration(minutes: 15)),
    actualDistance: actualDistance,
    actualDuration: actualDuration,
    estimatedFare: estimatedFare,
    actualFare: actualFare,
    paymentStatus: paymentStatus,
  );
}

Vehicle _vehicle({
  String id = 'vehicle-1',
  String plate = 'ABC-123',
  String make = 'Toyota',
  String model = 'Camry',
}) {
  return Vehicle(
    id: id,
    licensePlate: plate,
    make: make,
    model: model,
    year: 2022,
    color: 'White',
    vin: 'VIN-$id',
    insurancePolicyNumber: 'POL-$id',
    status: VehicleStatus.available,
    fuelType: FuelType.petrol,
    insuranceExpiryDate: DateTime(2027, 1, 1),
    registrationExpiryDate: DateTime(2027, 1, 1),
  );
}

void main() {
  test('trip report separates paid revenue from calculated fares', () {
    final trips = [
      _trip(
        id: 'paid',
        paymentStatus: PaymentStatus.completed,
        actualFare: 10,
        requestedAt: DateTime(2026, 1, 10, 9),
      ),
      _trip(
        id: 'pending',
        paymentStatus: PaymentStatus.pending,
        actualFare: 20,
        requestedAt: DateTime(2026, 1, 10, 10),
      ),
      _trip(
        id: 'failed',
        paymentStatus: PaymentStatus.failed,
        estimatedFare: 30,
        requestedAt: DateTime(2026, 1, 10, 11),
      ),
      _trip(
        id: 'refunded',
        paymentStatus: PaymentStatus.refunded,
        actualFare: 40,
        requestedAt: DateTime(2026, 1, 10, 12),
      ),
      _trip(
        id: 'cancelled',
        status: TripStatus.cancelled,
        paymentStatus: null,
        estimatedFare: 50,
        requestedAt: DateTime(2026, 1, 10, 13),
      ),
      _trip(
        id: 'outside-range',
        paymentStatus: PaymentStatus.completed,
        actualFare: 100,
        requestedAt: DateTime(2025, 12, 1, 9),
      ),
    ];

    final report = buildTripReportData(
      trips: trips,
      range: DateTimeRange(
        start: DateTime(2026, 1, 1),
        end: DateTime(2026, 1, 31),
      ),
    );

    expect(report.totalTrips, 5);
    expect(report.completed, 4);
    expect(report.cancelled, 1);
    expect(report.revenue, 10);
    expect(report.calculatedTotal, 100);
    expect(report.daily, hasLength(1));
    expect(report.daily.first.trips, 5);
    expect(report.daily.first.completed, 4);
    expect(report.daily.first.revenue, 10);
    expect(report.daily.first.calculatedTotal, 100);
  });

  test(
    'vehicle usage aggregates completed trips and keeps unused vehicles',
    () {
      final requested = DateTime(2026, 1, 10, 12);
      final trips = [
        _trip(
          id: 'paid',
          requestedAt: requested,
          actualFare: 25,
          actualDistance: 10,
          actualDuration: 30,
        ),
        _trip(
          id: 'pending',
          requestedAt: requested,
          paymentStatus: PaymentStatus.pending,
          actualFare: 15,
          actualDistance: 5,
          actualDuration: null,
          pickupTime: DateTime(2026, 1, 10, 10),
          dropoffTime: DateTime(2026, 1, 10, 10, 20),
        ),
        _trip(
          id: 'paid-2',
          requestedAt: requested,
          actualFare: 12,
          actualDistance: 7,
          actualDuration: null,
          pickupTime: DateTime(2026, 1, 10, 11),
          dropoffTime: DateTime(2026, 1, 10, 11, 10),
        ),
        _trip(
          id: 'cancelled',
          status: TripStatus.cancelled,
          requestedAt: requested,
          actualFare: 99,
          actualDistance: 100,
          actualDuration: 200,
        ),
      ];

      final stats = buildVehicleUsageStats(
        trips: trips,
        vehicles: [
          _vehicle(),
          _vehicle(
            id: 'vehicle-2',
            plate: 'XYZ-789',
            make: 'Honda',
            model: 'Civic',
          ),
        ],
        range: DateTimeRange(
          start: DateTime(2026, 1, 10),
          end: DateTime(2026, 1, 10),
        ),
        now: DateTime(2026, 1, 10, 13),
      );

      expect(stats, hasLength(2));
      expect(stats.first.vehicleId, 'vehicle-1');
      expect(stats.first.trips, 3);
      expect(stats.first.distanceKm, 22);
      expect(stats.first.drivingMinutes, 60);
      expect(stats.first.revenue, 37);
      expect(stats.first.utilizationPercent, closeTo(60 / 780 * 100, 0.0001));
      expect(stats.first.label, 'Toyota Camry · ABC-123');

      expect(stats.last.vehicleId, 'vehicle-2');
      expect(stats.last.trips, 0);
      expect(stats.last.distanceKm, 0);
      expect(stats.last.drivingMinutes, 0);
      expect(stats.last.revenue, 0);
      expect(stats.last.utilizationPercent, 0);
    },
  );
}
