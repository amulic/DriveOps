import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:driveops_mobile/features/driver/home/presentation/widgets/driver_header.dart';
import 'package:driveops_mobile/features/driver/home/presentation/widgets/driver_stats_row.dart';
import 'package:driveops_mobile/features/driver/home/presentation/widgets/trips_pie_chart.dart';
import 'package:driveops_mobile/features/driver/providers/map_providers.dart';
import 'package:driveops_mobile/services/config_api_service.dart';
import 'package:driveops_mobile/services/exceptions.dart';
import 'package:driveops_mobile/shared/models/trip.dart';
import 'package:driveops_mobile/shared/providers/auth_provider.dart';
import 'package:driveops_mobile/shared/providers/repository_providers.dart';
import 'package:driveops_mobile/shared/utils/money.dart';
import 'package:driveops_mobile/shared/widgets/notification_bell.dart';

class DriverHomeScreen extends ConsumerWidget {
  const DriverHomeScreen({super.key});

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final driverAsync = ref.watch(currentDriverProvider);
    final user = ref.watch(currentUserProvider);

    return Scaffold(
      backgroundColor: const Color(0xFF0F0F1A),
      appBar: AppBar(
        backgroundColor: const Color(0xFF1A1A2E),
        title: const Text('Home'),
        actions: [
          const NotificationBell(),
          IconButton(
            icon: const Icon(Icons.logout),
            tooltip: 'Sign out',
            onPressed: () => ref.read(authProvider.notifier).logout(),
          ),
        ],
      ),
      body: RefreshIndicator(
        onRefresh: () async {
          ref.invalidate(currentDriverProvider);
          ref.invalidate(driverTripsProvider);
        },
        child: driverAsync.when(
          loading: () => const Center(
            child: CircularProgressIndicator(color: Color(0xFF3B82F6)),
          ),
          error: (e, _) => _ErrorState(
            message: 'Failed to load driver profile: $e',
            onRetry: () => ref.invalidate(currentDriverProvider),
          ),
          data: (driver) {
            if (driver == null) {
              return _ErrorState(
                message:
                    'No driver profile is linked to this account '
                    '(${user?.email ?? 'unknown'}). Ask your dispatcher to '
                    'create one.',
                onRetry: () => ref.invalidate(currentDriverProvider),
              );
            }

            return ListView(
              padding: const EdgeInsets.all(16),
              children: [
                DriverHeader(driver: driver),
                const SizedBox(height: 20),
                DriverStatsRow(driver: driver),
                const SizedBox(height: 20),
                _AvailableTripsCard(isOnline: driver.isOnline),
                const SizedBox(height: 20),
                const TripsPieChart(),
              ],
            );
          },
        ),
      ),
    );
  }
}

/// Free, unassigned trips a driver can claim directly (dispatcher assignment
/// remains available as the alternative path).
class _AvailableTripsCard extends ConsumerStatefulWidget {
  final bool isOnline;

  const _AvailableTripsCard({required this.isOnline});

  @override
  ConsumerState<_AvailableTripsCard> createState() =>
      _AvailableTripsCardState();
}

class _AvailableTripsCardState extends ConsumerState<_AvailableTripsCard> {
  String? _claimingTripId;

  Future<void> _claim(Trip trip) async {
    setState(() => _claimingTripId = trip.id);
    try {
      await ref.read(tripActionsProvider).claimTrip(trip.id);
      if (mounted) {
        ScaffoldMessenger.of(context).showSnackBar(
          const SnackBar(
            content: Text('Trip claimed — open the Map tab to start it.'),
          ),
        );
      }
    } catch (e) {
      ref.invalidate(openTripsProvider);
      if (mounted) {
        ScaffoldMessenger.of(context).showSnackBar(
          SnackBar(
            content: Text(
              userFacingErrorMessage(
                e,
                fallback: 'Could not claim the trip. Please try again.',
              ),
            ),
          ),
        );
      }
    } finally {
      if (mounted) setState(() => _claimingTripId = null);
    }
  }

  @override
  Widget build(BuildContext context) {
    final tripsAsync = ref.watch(openTripsProvider);
    final currency = ref.watch(currencyCodeProvider);

    return Container(
      width: double.infinity,
      padding: const EdgeInsets.all(16),
      decoration: BoxDecoration(
        color: const Color(0xFF1A1A2E),
        borderRadius: BorderRadius.circular(16),
        border: Border.all(color: Colors.white.withValues(alpha: 0.06)),
      ),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Row(
            children: [
              const Icon(
                Icons.local_taxi_outlined,
                color: Color(0xFF3B82F6),
                size: 20,
              ),
              const SizedBox(width: 8),
              const Expanded(
                child: Text(
                  'Available trips',
                  style: TextStyle(
                    color: Colors.white,
                    fontSize: 15,
                    fontWeight: FontWeight.w600,
                  ),
                ),
              ),
              IconButton(
                tooltip: 'Refresh',
                icon: const Icon(
                  Icons.refresh,
                  color: Colors.white54,
                  size: 18,
                ),
                onPressed: () => ref.invalidate(openTripsProvider),
              ),
            ],
          ),
          const SizedBox(height: 4),
          if (!widget.isOnline)
            const Text(
              'Go online to see and claim nearby trip requests.',
              style: TextStyle(color: Colors.white54, fontSize: 12),
            )
          else
            tripsAsync.when(
              loading: () => const Padding(
                padding: EdgeInsets.symmetric(vertical: 16),
                child: Center(
                  child: CircularProgressIndicator(
                    color: Color(0xFF3B82F6),
                    strokeWidth: 2,
                  ),
                ),
              ),
              error: (e, _) => Text(
                userFacingErrorMessage(
                  e,
                  fallback: 'Failed to load available trips.',
                ),
                style: const TextStyle(color: Color(0xFFEF4444), fontSize: 12),
              ),
              data: (trips) {
                if (trips.isEmpty) {
                  return const Text(
                    'No open trips right now. New requests appear here.',
                    style: TextStyle(color: Colors.white54, fontSize: 12),
                  );
                }
                return Column(
                  children: [
                    for (final trip in trips)
                      _AvailableTripTile(
                        trip: trip,
                        currency: currency,
                        isClaiming: _claimingTripId == trip.id,
                        disabled: _claimingTripId != null,
                        onClaim: () => _claim(trip),
                      ),
                  ],
                );
              },
            ),
        ],
      ),
    );
  }
}

class _AvailableTripTile extends StatelessWidget {
  final Trip trip;
  final String currency;
  final bool isClaiming;
  final bool disabled;
  final VoidCallback onClaim;

  const _AvailableTripTile({
    required this.trip,
    required this.currency,
    required this.isClaiming,
    required this.disabled,
    required this.onClaim,
  });

  @override
  Widget build(BuildContext context) {
    return Container(
      margin: const EdgeInsets.only(top: 8),
      padding: const EdgeInsets.all(10),
      decoration: BoxDecoration(
        color: const Color(0xFF252538),
        borderRadius: BorderRadius.circular(10),
      ),
      child: Row(
        children: [
          Expanded(
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Row(
                  children: [
                    const Icon(
                      Icons.trip_origin,
                      color: Color(0xFF22C55E),
                      size: 13,
                    ),
                    const SizedBox(width: 6),
                    Expanded(
                      child: Text(
                        trip.pickupAddress,
                        maxLines: 1,
                        overflow: TextOverflow.ellipsis,
                        style: const TextStyle(
                          color: Colors.white,
                          fontSize: 12,
                        ),
                      ),
                    ),
                  ],
                ),
                const SizedBox(height: 4),
                Row(
                  children: [
                    const Icon(
                      Icons.location_on,
                      color: Color(0xFFEF4444),
                      size: 13,
                    ),
                    const SizedBox(width: 6),
                    Expanded(
                      child: Text(
                        trip.dropoffAddress,
                        maxLines: 1,
                        overflow: TextOverflow.ellipsis,
                        style: const TextStyle(
                          color: Colors.white70,
                          fontSize: 12,
                        ),
                      ),
                    ),
                  ],
                ),
                const SizedBox(height: 6),
                Text(
                  '${formatMoney(trip.estimatedFare, currency)}'
                  '${trip.estimatedDistance != null ? ' · ${trip.estimatedDistance!.toStringAsFixed(1)} km' : ''}',
                  style: const TextStyle(color: Colors.white54, fontSize: 11),
                ),
                if (!trip.canClaim && trip.claimBlockedReason != null) ...[
                  const SizedBox(height: 6),
                  Row(
                    crossAxisAlignment: CrossAxisAlignment.start,
                    children: [
                      const Icon(
                        Icons.info_outline,
                        color: Color(0xFFF59E0B),
                        size: 13,
                      ),
                      const SizedBox(width: 4),
                      Expanded(
                        child: Text(
                          trip.claimBlockedReason!,
                          style: const TextStyle(
                            color: Color(0xFFF59E0B),
                            fontSize: 11,
                          ),
                        ),
                      ),
                    ],
                  ),
                ],
              ],
            ),
          ),
          const SizedBox(width: 10),
          FilledButton(
            onPressed: disabled || !trip.canClaim ? null : onClaim,
            style: FilledButton.styleFrom(
              backgroundColor: const Color(0xFF3B82F6),
              minimumSize: const Size(0, 34),
              padding: const EdgeInsets.symmetric(horizontal: 14),
            ),
            child: isClaiming
                ? const SizedBox(
                    width: 14,
                    height: 14,
                    child: CircularProgressIndicator(
                      strokeWidth: 2,
                      color: Colors.white,
                    ),
                  )
                : const Text('Claim', style: TextStyle(fontSize: 12)),
          ),
        ],
      ),
    );
  }
}

class _ErrorState extends StatelessWidget {
  final String message;
  final VoidCallback onRetry;

  const _ErrorState({required this.message, required this.onRetry});

  @override
  Widget build(BuildContext context) {
    return ListView(
      children: [
        const SizedBox(height: 120),
        const Icon(Icons.error_outline, color: Color(0xFFEF4444), size: 48),
        const SizedBox(height: 16),
        Padding(
          padding: const EdgeInsets.symmetric(horizontal: 32),
          child: Text(
            message,
            textAlign: TextAlign.center,
            style: const TextStyle(color: Colors.white70, fontSize: 14),
          ),
        ),
        const SizedBox(height: 24),
        Center(
          child: ElevatedButton(
            onPressed: onRetry,
            style: ElevatedButton.styleFrom(
              backgroundColor: const Color(0xFF3B82F6),
              foregroundColor: Colors.white,
            ),
            child: const Text('Retry'),
          ),
        ),
      ],
    );
  }
}
