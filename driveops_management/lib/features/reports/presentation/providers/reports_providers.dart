import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:driveops_management/shared/models/driver.dart';
import 'package:driveops_management/shared/models/trip.dart';
import 'package:driveops_management/shared/models/vehicle.dart';
import 'package:driveops_management/shared/providers/repository_providers.dart';

class ReportDateRangeNotifier extends Notifier<DateTimeRange?> {
  @override
  DateTimeRange? build() => null;

  void setRange(DateTimeRange? range) => state = range;
}

final reportDateRangeProvider =
    NotifierProvider<ReportDateRangeNotifier, DateTimeRange?>(
      ReportDateRangeNotifier.new,
    );

class DailyTripStats {
  final DateTime date;
  final int trips;
  final int completed;
  final double revenue;
  final double calculatedTotal;

  const DailyTripStats({
    required this.date,
    required this.trips,
    required this.completed,
    required this.revenue,
    required this.calculatedTotal,
  });
}

class TripReportData {
  final DateTimeRange? range;
  final int totalTrips;
  final int completed;
  final int cancelled;
  final double revenue;
  final double calculatedTotal;
  final List<DailyTripStats> daily;

  const TripReportData({
    required this.range,
    required this.totalTrips,
    required this.completed,
    required this.cancelled,
    required this.revenue,
    required this.calculatedTotal,
    required this.daily,
  });
}

class VehicleUsageStats {
  final String vehicleId;
  final String licensePlate;
  final String make;
  final String model;
  final int trips;
  final double distanceKm;
  final int drivingMinutes;
  final double utilizationPercent;
  final double revenue;

  const VehicleUsageStats({
    required this.vehicleId,
    required this.licensePlate,
    required this.make,
    required this.model,
    required this.trips,
    required this.distanceKm,
    required this.drivingMinutes,
    required this.utilizationPercent,
    required this.revenue,
  });

  String get label {
    final details = [make, model].where((part) => part.isNotEmpty).join(' ');
    if (details.isEmpty) return licensePlate;
    if (licensePlate.isEmpty) return details;
    return '$details · $licensePlate';
  }
}

class _DailyAccumulator {
  int trips = 0;
  int completed = 0;
  double revenue = 0.0;
  double calculatedTotal = 0.0;
}

class _VehicleAccumulator {
  int trips = 0;
  double distanceKm = 0.0;
  int drivingMinutes = 0;
  double revenue = 0.0;
}

DateTime _startOfDay(DateTime date) =>
    DateTime(date.year, date.month, date.day);

DateTime _endOfDay(DateTime date) =>
    DateTime(date.year, date.month, date.day, 23, 59, 59, 999);

double _tripFare(Trip trip) => trip.actualFare ?? trip.estimatedFare ?? 0.0;

bool _isPaid(Trip trip) => trip.paymentStatus == PaymentStatus.completed;

int _tripDrivingMinutes(Trip trip) {
  if (trip.actualDuration != null) return trip.actualDuration!;
  if (trip.pickupTime != null && trip.dropoffTime != null) {
    final minutes = trip.dropoffTime!.difference(trip.pickupTime!).inMinutes;
    return minutes > 0 ? minutes : 0;
  }
  return 0;
}

List<Trip> _filterTripsByRange(List<Trip> trips, DateTimeRange? range) {
  if (range == null) return trips;
  final start = _startOfDay(range.start);
  final end = _endOfDay(range.end);
  return trips
      .where(
        (trip) =>
            !trip.requestedAt.isBefore(start) && !trip.requestedAt.isAfter(end),
      )
      .toList();
}

TripReportData buildTripReportData({
  required List<Trip> trips,
  DateTimeRange? range,
}) {
  final filtered = _filterTripsByRange(trips, range);
  final completedTrips = filtered
      .where((t) => t.tripStatus == TripStatus.completed)
      .toList();

  final revenue = completedTrips
      .where(_isPaid)
      .fold<double>(0.0, (sum, trip) => sum + _tripFare(trip));
  final calculatedTotal = completedTrips.fold<double>(
    0.0,
    (sum, trip) => sum + _tripFare(trip),
  );

  final dailyMap = <DateTime, _DailyAccumulator>{};
  for (final trip in filtered) {
    final day = _startOfDay(trip.requestedAt);
    final accumulator = dailyMap.putIfAbsent(day, () => _DailyAccumulator());
    accumulator.trips++;
    if (trip.tripStatus == TripStatus.completed) {
      final fare = _tripFare(trip);
      accumulator.completed++;
      accumulator.calculatedTotal += fare;
      if (_isPaid(trip)) {
        accumulator.revenue += fare;
      }
    }
  }

  final daily =
      dailyMap.entries
          .map(
            (entry) => DailyTripStats(
              date: entry.key,
              trips: entry.value.trips,
              completed: entry.value.completed,
              revenue: entry.value.revenue,
              calculatedTotal: entry.value.calculatedTotal,
            ),
          )
          .toList()
        ..sort((a, b) => b.date.compareTo(a.date));

  return TripReportData(
    range: range,
    totalTrips: filtered.length,
    completed: completedTrips.length,
    cancelled: filtered
        .where((t) => t.tripStatus == TripStatus.cancelled)
        .length,
    revenue: revenue,
    calculatedTotal: calculatedTotal,
    daily: daily,
  );
}

List<VehicleUsageStats> buildVehicleUsageStats({
  required List<Trip> trips,
  required List<Vehicle> vehicles,
  DateTimeRange? range,
  DateTime? now,
}) {
  final currentTime = now ?? DateTime.now();
  final filtered = _filterTripsByRange(trips, range);
  final vehiclePlates = <String, String>{};
  final byVehicle = <String, _VehicleAccumulator>{};

  for (final trip in filtered) {
    if (trip.tripStatus != TripStatus.completed) continue;
    final vehicleId = trip.vehicleId;
    if (vehicleId == null || vehicleId.isEmpty) continue;

    final plate = trip.vehiclePlate;
    if (plate != null && plate.isNotEmpty) {
      vehiclePlates.putIfAbsent(vehicleId, () => plate);
    }

    final accumulator = byVehicle.putIfAbsent(
      vehicleId,
      () => _VehicleAccumulator(),
    );
    accumulator.trips++;
    accumulator.distanceKm += trip.actualDistance ?? 0.0;
    accumulator.drivingMinutes += _tripDrivingMinutes(trip);
    if (_isPaid(trip)) {
      accumulator.revenue += _tripFare(trip);
    }
  }

  final DateTime periodStart;
  final DateTime periodEnd;
  if (range != null) {
    periodStart = _startOfDay(range.start);
    final rangeEnd = _endOfDay(range.end);
    periodEnd = rangeEnd.isAfter(currentTime) ? currentTime : rangeEnd;
  } else if (filtered.isNotEmpty) {
    periodStart = filtered
        .map((trip) => trip.requestedAt)
        .reduce((a, b) => a.isBefore(b) ? a : b);
    periodEnd = currentTime;
  } else {
    periodStart = currentTime;
    periodEnd = currentTime;
  }
  final periodMinutes = periodEnd.difference(periodStart).inMinutes;

  VehicleUsageStats toStats({
    required String vehicleId,
    required String licensePlate,
    required String make,
    required String model,
  }) {
    final accumulator = byVehicle[vehicleId] ?? _VehicleAccumulator();
    final utilization = periodMinutes > 0
        ? (accumulator.drivingMinutes / periodMinutes * 100)
              .clamp(0.0, 100.0)
              .toDouble()
        : 0.0;
    return VehicleUsageStats(
      vehicleId: vehicleId,
      licensePlate: licensePlate,
      make: make,
      model: model,
      trips: accumulator.trips,
      distanceKm: accumulator.distanceKm,
      drivingMinutes: accumulator.drivingMinutes,
      utilizationPercent: utilization,
      revenue: accumulator.revenue,
    );
  }

  final stats = <VehicleUsageStats>[];
  final seen = <String>{};
  for (final vehicle in vehicles) {
    seen.add(vehicle.id);
    stats.add(
      toStats(
        vehicleId: vehicle.id,
        licensePlate: vehicle.licensePlate,
        make: vehicle.make,
        model: vehicle.model,
      ),
    );
  }
  for (final vehicleId in byVehicle.keys) {
    if (seen.contains(vehicleId)) continue;
    stats.add(
      toStats(
        vehicleId: vehicleId,
        licensePlate: vehiclePlates[vehicleId] ?? '',
        make: '',
        model: '',
      ),
    );
  }

  stats.sort((a, b) {
    final revenueCompare = b.revenue.compareTo(a.revenue);
    if (revenueCompare != 0) return revenueCompare;
    return a.licensePlate.compareTo(b.licensePlate);
  });
  return stats;
}

final tripsReportProvider = FutureProvider<TripReportData>((ref) async {
  final trips = await ref.watch(allTripsProvider.future);
  final range = ref.watch(reportDateRangeProvider);
  return buildTripReportData(trips: trips, range: range);
});

final vehicleUsageReportProvider = FutureProvider<List<VehicleUsageStats>>((
  ref,
) async {
  final trips = await ref.watch(allTripsProvider.future);
  final vehicles = await ref.watch(allVehiclesProvider.future);
  final range = ref.watch(reportDateRangeProvider);
  return buildVehicleUsageStats(trips: trips, vehicles: vehicles, range: range);
});

final driverScoreboardReportProvider = FutureProvider<List<Driver>>((
  ref,
) async {
  final drivers = await ref.watch(allDriversProvider.future);
  final sorted = List<Driver>.from(drivers)
    ..sort((a, b) {
      final ratingCompare = b.rating.compareTo(a.rating);
      if (ratingCompare != 0) return ratingCompare;
      return b.totalTrips.compareTo(a.totalTrips);
    });
  return sorted;
});
