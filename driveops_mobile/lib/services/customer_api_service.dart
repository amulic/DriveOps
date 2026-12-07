import 'package:dio/dio.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:driveops_mobile/services/api_service.dart';
import 'package:driveops_mobile/services/exceptions.dart';
import 'package:driveops_mobile/shared/models/customer.dart';
import 'package:driveops_mobile/shared/dtos/requests/customer_requests.dart';
import 'package:driveops_mobile/config/api_config.dart';

final customerApiServiceProvider = Provider<CustomerApiService>((ref) {
  final apiService = ref.watch(apiServiceProvider);
  return CustomerApiService(apiService);
});

class CustomerApiService {
  final ApiService _api;

  CustomerApiService(this._api);

  Future<Customer?> getCustomerByKeycloakId(String keycloakId) async {
    try {
      final response = await _api.get(
        '${ApiConfig.customerEndpoint}/keycloak/$keycloakId',
      );
      return Customer.fromJson(response.data as Map<String, dynamic>);
    } on DioException catch (e) {
      // Only "profile does not exist" means onboarding is needed. Auth,
      // network, and server failures must surface as errors so the gate can
      // offer retry / re-login instead of creating a duplicate profile.
      if (e.response?.statusCode == 404) return null;
      throw ApiException.fromDioError(e);
    }
  }

  Future<Customer> getCustomer(String id) async {
    final response = await _api.get('${ApiConfig.customerEndpoint}/$id');
    return Customer.fromJson(response.data as Map<String, dynamic>);
  }

  Future<Customer> createCustomer(CreateCustomerRequest request) async {
    final response = await _api.post(
      ApiConfig.customerEndpoint,
      data: request.toJson(),
    );
    return Customer.fromJson(response.data as Map<String, dynamic>);
  }

  Future<Customer> updateCustomer(
    String id,
    UpdateCustomerRequest request,
  ) async {
    final response = await _api.put(
      '${ApiConfig.customerEndpoint}/$id',
      data: request.toJson(),
    );
    return Customer.fromJson(response.data as Map<String, dynamic>);
  }
}
