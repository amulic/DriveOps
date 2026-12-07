import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:driveops_management/config/api_config.dart';
import 'package:driveops_management/services/api_service.dart';
import 'package:driveops_management/shared/models/customer.dart';

final customerApiServiceProvider = Provider<CustomerApiService>((ref) {
  return CustomerApiService(ref.watch(apiServiceProvider));
});

class CustomerApiService {
  final ApiService _api;

  CustomerApiService(this._api);

  Future<List<Customer>> getAllCustomers() async {
    final response = await _api.get(
      ApiConfig.customerEndpoint,
      queryParameters: {'pageSize': 100},
    );
    final data = response.data as Map<String, dynamic>;
    final items = data['items'] as List<dynamic>;
    return items
        .map((json) => Customer.fromJson(json as Map<String, dynamic>))
        .toList();
  }
}
