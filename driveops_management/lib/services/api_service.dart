import 'package:dio/dio.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:driveops_management/config/api_config.dart';
import 'package:driveops_management/shared/providers/auth_provider.dart';
import 'package:driveops_management/services/auth_service.dart';

final dioProvider = Provider<Dio>((ref) {
  final dio = Dio(
    BaseOptions(
      baseUrl: ApiConfig.apiBaseUrl,
      connectTimeout: const Duration(seconds: 30),
      receiveTimeout: const Duration(seconds: 30),
      headers: {'Content-Type': 'application/json'},
    ),
  );

  dio.interceptors.add(_AuthInterceptor(ref, dio));

  return dio;
});

class _AuthInterceptor extends Interceptor {
  final Ref _ref;
  final Dio _dio;
  final AuthService _authService = AuthService();

  _AuthInterceptor(this._ref, this._dio);

  @override
  void onRequest(
    RequestOptions options,
    RequestInterceptorHandler handler,
  ) async {
    final token = await _authService.getAccessToken();
    if (token != null) {
      options.headers['Authorization'] = 'Bearer $token';
    }
    return handler.next(options);
  }

  @override
  void onError(DioException error, ErrorInterceptorHandler handler) async {
    if (error.response?.statusCode == 401) {
      final refreshed = await _authService.refreshToken();
      if (refreshed != null) {
        final retryResponse = await _retryRequest(
          error.requestOptions,
          refreshed.accessToken,
        );
        return handler.resolve(retryResponse);
      }
      _ref.read(authProvider.notifier).logout();
    }
    return handler.next(error);
  }

  Future<Response> _retryRequest(
    RequestOptions requestOptions,
    String token,
  ) async {
    final options = Options(
      method: requestOptions.method,
      headers: {...requestOptions.headers, 'Authorization': 'Bearer $token'},
    );
    return _dio.request<dynamic>(
      requestOptions.path,
      data: requestOptions.data,
      queryParameters: requestOptions.queryParameters,
      options: options,
    );
  }
}

class ApiService {
  final Dio _dio;

  ApiService(this._dio);

  Future<Response<T>> get<T>(
    String path, {
    Map<String, dynamic>? queryParameters,
  }) async {
    return _dio.get<T>(path, queryParameters: queryParameters);
  }

  Future<Response<T>> post<T>(
    String path, {
    dynamic data,
    Map<String, dynamic>? queryParameters,
  }) async {
    return _dio.post<T>(path, data: data, queryParameters: queryParameters);
  }

  Future<Response<T>> put<T>(
    String path, {
    dynamic data,
    Map<String, dynamic>? queryParameters,
  }) async {
    return _dio.put<T>(path, data: data, queryParameters: queryParameters);
  }

  Future<Response<T>> patch<T>(
    String path, {
    dynamic data,
    Map<String, dynamic>? queryParameters,
  }) async {
    return _dio.patch<T>(path, data: data, queryParameters: queryParameters);
  }

  Future<Response<T>> delete<T>(
    String path, {
    Map<String, dynamic>? queryParameters,
  }) async {
    return _dio.delete<T>(path, queryParameters: queryParameters);
  }

  static const int maxPageSize = 100;

  /// Fetches every page of a paginated endpoint and returns the combined
  /// `items`. Stops when the server reports no next page, or defensively when
  /// a response is empty or lacks pagination metadata.
  Future<List<dynamic>> getAllPages(
    String path, {
    Map<String, dynamic>? queryParameters,
    int pageSize = maxPageSize,
  }) async {
    final allItems = <dynamic>[];
    var page = 1;

    while (true) {
      final response = await _dio.get<dynamic>(
        path,
        queryParameters: {
          ...?queryParameters,
          'page': page,
          'pageSize': pageSize,
        },
      );
      final data = response.data;
      if (data is! Map<String, dynamic>) break;
      final items = data['items'];
      if (items is! List) break;
      allItems.addAll(items);
      if (items.isEmpty) break;

      final hasNextPage = data['hasNextPage'];
      final totalPages = data['totalPages'];
      final hasMore = hasNextPage is bool
          ? hasNextPage
          : totalPages is num
          ? page < totalPages
          : false;
      if (!hasMore) break;
      page++;
    }

    return allItems;
  }
}

final apiServiceProvider = Provider<ApiService>((ref) {
  final dio = ref.watch(dioProvider);
  return ApiService(dio);
});
