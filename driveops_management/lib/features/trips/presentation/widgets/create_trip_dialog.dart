import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:driveops_management/features/trips/presentation/providers/trips_providers.dart';
import 'package:driveops_management/services/trip_api_service.dart';
import 'package:driveops_management/shared/dtos/requests/trip_requests.dart';
import 'package:driveops_management/shared/models/customer.dart';
import 'package:driveops_management/shared/models/trip.dart';

/// Dispatcher flow: create a trip on behalf of a customer.
class CreateTripDialog extends ConsumerStatefulWidget {
  const CreateTripDialog({super.key});

  static Future<bool?> show(BuildContext context) {
    return showDialog<bool>(
      context: context,
      builder: (_) => const CreateTripDialog(),
    );
  }

  @override
  ConsumerState<CreateTripDialog> createState() => _CreateTripDialogState();
}

class _CreateTripDialogState extends ConsumerState<CreateTripDialog> {
  final _pickupAddress = TextEditingController(text: 'Mostar center');
  final _dropoffAddress = TextEditingController();
  final _pickupLat = TextEditingController(text: '43.3438');
  final _pickupLng = TextEditingController(text: '17.8078');
  final _dropoffLat = TextEditingController();
  final _dropoffLng = TextEditingController();

  String? _customerId;
  TripType _tripType = TripType.standard;
  PaymentMethod _paymentMethod = PaymentMethod.cash;
  DateTime? _scheduledAt;
  bool _submitting = false;
  String? _error;

  @override
  void dispose() {
    _pickupAddress.dispose();
    _dropoffAddress.dispose();
    _pickupLat.dispose();
    _pickupLng.dispose();
    _dropoffLat.dispose();
    _dropoffLng.dispose();
    super.dispose();
  }

  Future<void> _pickSchedule() async {
    final now = DateTime.now();
    final initial = _scheduledAt ?? now.add(const Duration(hours: 1));
    final date = await showDatePicker(
      context: context,
      initialDate: initial,
      firstDate: now,
      lastDate: now.add(const Duration(days: 60)),
      helpText: 'Select pickup date',
    );
    if (date == null || !mounted) return;
    final time = await showTimePicker(
      context: context,
      initialTime: TimeOfDay.fromDateTime(initial),
      helpText: 'Select pickup time',
    );
    if (time == null || !mounted) return;
    final picked =
        DateTime(date.year, date.month, date.day, time.hour, time.minute);
    if (!picked.isAfter(DateTime.now())) {
      setState(() => _error = 'Choose a pickup time in the future.');
      return;
    }
    setState(() {
      _scheduledAt = picked;
      _error = null;
    });
  }

  double? _parse(TextEditingController controller) =>
      double.tryParse(controller.text.trim().replaceAll(',', '.'));

  Future<void> _submit() async {
    final customerId = _customerId;
    final pickupLat = _parse(_pickupLat);
    final pickupLng = _parse(_pickupLng);
    final dropoffLat = _parse(_dropoffLat);
    final dropoffLng = _parse(_dropoffLng);

    if (customerId == null) {
      setState(() => _error = 'Select a customer.');
      return;
    }
    if (_pickupAddress.text.trim().isEmpty ||
        _dropoffAddress.text.trim().isEmpty) {
      setState(() => _error = 'Pickup and dropoff addresses are required.');
      return;
    }
    if (pickupLat == null || pickupLng == null) {
      setState(() => _error = 'Enter valid pickup coordinates.');
      return;
    }
    if (dropoffLat == null || dropoffLng == null) {
      setState(() => _error = 'Enter valid dropoff coordinates.');
      return;
    }

    setState(() {
      _submitting = true;
      _error = null;
    });

    try {
      await ref.read(tripApiServiceProvider).createTrip(CreateTripRequest(
            customerId: customerId,
            tripType: _tripType.toInt(),
            pickupLatitude: pickupLat,
            pickupLongitude: pickupLng,
            pickupAddress: _pickupAddress.text.trim(),
            dropoffLatitude: dropoffLat,
            dropoffLongitude: dropoffLng,
            dropoffAddress: _dropoffAddress.text.trim(),
            paymentMethod: _paymentMethod.toInt(),
            scheduledAt: _scheduledAt,
          ));
      if (mounted) Navigator.of(context).pop(true);
    } catch (e) {
      if (mounted) {
        setState(() {
          _submitting = false;
          _error = 'Could not create the trip: $e';
        });
      }
    }
  }

  @override
  Widget build(BuildContext context) {
    final customersAsync = ref.watch(customersAsyncProvider);

    return AlertDialog(
      backgroundColor: const Color(0xFF1A1A2E),
      title: const Text('Create Trip', style: TextStyle(color: Colors.white)),
      content: SizedBox(
        width: 460,
        child: SingleChildScrollView(
          child: Column(
            mainAxisSize: MainAxisSize.min,
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              customersAsync.when(
                loading: () => const LinearProgressIndicator(
                    color: Color(0xFF3B82F6)),
                error: (e, _) => Text(
                  'Failed to load customers: $e',
                  style: const TextStyle(color: Color(0xFFEF4444)),
                ),
                data: (customers) => DropdownButtonFormField<String>(
                  initialValue:
                      customers.any((c) => c.id == _customerId)
                          ? _customerId
                          : null,
                  dropdownColor: const Color(0xFF252538),
                  style: const TextStyle(color: Colors.white),
                  decoration: _decoration('Customer'),
                  items: customers
                      .map((Customer c) => DropdownMenuItem(
                            value: c.id,
                            child: Text('${c.name} · ${c.phoneNumber}'),
                          ))
                      .toList(),
                  onChanged: (value) => setState(() => _customerId = value),
                ),
              ),
              const SizedBox(height: 12),
              _textField(_pickupAddress, 'Pickup address'),
              const SizedBox(height: 8),
              Row(
                children: [
                  Expanded(child: _textField(_pickupLat, 'Pickup latitude')),
                  const SizedBox(width: 8),
                  Expanded(child: _textField(_pickupLng, 'Pickup longitude')),
                ],
              ),
              const SizedBox(height: 12),
              _textField(_dropoffAddress, 'Dropoff address'),
              const SizedBox(height: 8),
              Row(
                children: [
                  Expanded(child: _textField(_dropoffLat, 'Dropoff latitude')),
                  const SizedBox(width: 8),
                  Expanded(child: _textField(_dropoffLng, 'Dropoff longitude')),
                ],
              ),
              const SizedBox(height: 12),
              Row(
                children: [
                  Expanded(
                    child: DropdownButtonFormField<TripType>(
                      initialValue: _tripType,
                      dropdownColor: const Color(0xFF252538),
                      style: const TextStyle(color: Colors.white),
                      decoration: _decoration('Trip type'),
                      items: TripType.values
                          .map((t) => DropdownMenuItem(
                                value: t,
                                child: Text(_tripTypeLabel(t)),
                              ))
                          .toList(),
                      onChanged: (value) => setState(
                          () => _tripType = value ?? TripType.standard),
                    ),
                  ),
                  const SizedBox(width: 8),
                  Expanded(
                    child: DropdownButtonFormField<PaymentMethod>(
                      initialValue: _paymentMethod,
                      dropdownColor: const Color(0xFF252538),
                      style: const TextStyle(color: Colors.white),
                      decoration: _decoration('Payment'),
                      items: const [
                        DropdownMenuItem(
                          value: PaymentMethod.cash,
                          child: Text('Cash'),
                        ),
                        DropdownMenuItem(
                          value: PaymentMethod.creditCard,
                          child: Text('Credit card'),
                        ),
                      ],
                      onChanged: (value) => setState(
                          () => _paymentMethod = value ?? PaymentMethod.cash),
                    ),
                  ),
                ],
              ),
              const SizedBox(height: 14),
              Row(
                children: [
                  const Text('Pickup time',
                      style: TextStyle(color: Colors.white54, fontSize: 13)),
                  const SizedBox(width: 12),
                  ChoiceChip(
                    label: const Text('Now'),
                    selected: _scheduledAt == null,
                    onSelected: (_) => setState(() => _scheduledAt = null),
                  ),
                  const SizedBox(width: 8),
                  ChoiceChip(
                    label: Text(_scheduledAt == null
                        ? 'Schedule'
                        : _formatSchedule(_scheduledAt!)),
                    selected: _scheduledAt != null,
                    onSelected: (_) => _pickSchedule(),
                  ),
                ],
              ),
              if (_error != null) ...[
                const SizedBox(height: 12),
                Text(
                  _error!,
                  style:
                      const TextStyle(color: Color(0xFFEF4444), fontSize: 12),
                ),
              ],
            ],
          ),
        ),
      ),
      actions: [
        TextButton(
          onPressed: _submitting ? null : () => Navigator.of(context).pop(),
          child: const Text('Cancel'),
        ),
        FilledButton(
          onPressed: _submitting ? null : _submit,
          child: _submitting
              ? const SizedBox(
                  width: 16,
                  height: 16,
                  child: CircularProgressIndicator(
                      strokeWidth: 2, color: Colors.white),
                )
              : const Text('Create Trip'),
        ),
      ],
    );
  }

  InputDecoration _decoration(String label) => InputDecoration(
        labelText: label,
        labelStyle: const TextStyle(color: Colors.white54),
        filled: true,
        fillColor: const Color(0xFF252538),
        border: OutlineInputBorder(
          borderRadius: BorderRadius.circular(8),
          borderSide: BorderSide.none,
        ),
      );

  Widget _textField(TextEditingController controller, String label) {
    return TextField(
      controller: controller,
      style: const TextStyle(color: Colors.white),
      decoration: _decoration(label),
    );
  }

  String _formatSchedule(DateTime dateTime) {
    const months = [
      'Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun',
      'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'
    ];
    final local = dateTime.toLocal();
    final hour = local.hour.toString().padLeft(2, '0');
    final minute = local.minute.toString().padLeft(2, '0');
    return '${months[local.month - 1]} ${local.day}, $hour:$minute';
  }

  String _tripTypeLabel(TripType type) => switch (type) {
        TripType.standard => 'Standard',
        TripType.premium => 'Premium',
        TripType.shared => 'Shared',
      };
}
