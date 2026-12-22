import 'package:dio/dio.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:driveops_mobile/config/api_config.dart';
import 'package:driveops_mobile/shared/providers/auth_provider.dart';
import 'package:driveops_mobile/services/auth_service.dart';
import 'package:driveops_mobile/services/exceptions.dart';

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
  static const _retriedKey = '_authRetried';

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
    final alreadyRetried = error.requestOptions.extra[_retriedKey] == true;

    // Refresh once and retry. Only a definitive rejection (revoked refresh
    // token, or a freshly minted token still getting 401) ends the session;
    // transient refresh/network failures keep the tokens so a network blip
    // never forces an unexpected re-login.
    if (error.response?.statusCode == 401 && !alreadyRetried) {
      final refreshed = await _refreshOnce();
      if (refreshed != null) {
        try {
          final retryResponse = await _retryRequest(
            error.requestOptions,
            refreshed.accessToken,
          );
          if (retryResponse.statusCode != 401) {
            return handler.resolve(retryResponse);
          }
          // A freshly minted token was rejected -> the session is genuinely dead.
          await _expire();
        } catch (_) {
          // Transient failure on the retry: keep the session.
        }
      } else if (AuthService.sessionInvalidated) {
        // Refresh was definitively rejected (revoked). Transient refresh
        // failures leave the tokens intact, so they never force a re-login.
        await _expire();
      }
    }
    return handler.next(error);
  }

  Future<void> _expire() => _ref
      .read(authProvider.notifier)
      .expireSession('Your session is no longer valid. Please sign in again.');

  // AuthService.refreshToken() is globally single-flight (shared static).
  Future<AuthTokens?> _refreshOnce() => _authService.refreshToken();

  Future<Response> _retryRequest(
    RequestOptions requestOptions,
    String token,
  ) async {
    final options = Options(
      method: requestOptions.method,
      extra: {...requestOptions.extra, _retriedKey: true},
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

  /// Converts every transport/HTTP failure into a user-facing [ApiException]
  /// so repositories and screens never see raw Dio details.
  Future<Response<T>> _request<T>(Future<Response<T>> Function() call) async {
    try {
      return await call();
    } on DioException catch (e) {
      throw ApiException.fromDioError(e);
    }
  }

  Future<Response<T>> get<T>(
    String path, {
    Map<String, dynamic>? queryParameters,
  }) {
    return _request(() => _dio.get<T>(path, queryParameters: queryParameters));
  }

  Future<Response<T>> post<T>(
    String path, {
    dynamic data,
    Map<String, dynamic>? queryParameters,
  }) {
    return _request(
      () => _dio.post<T>(path, data: data, queryParameters: queryParameters),
    );
  }

  Future<Response<T>> put<T>(
    String path, {
    dynamic data,
    Map<String, dynamic>? queryParameters,
  }) {
    return _request(
      () => _dio.put<T>(path, data: data, queryParameters: queryParameters),
    );
  }

  Future<Response<T>> patch<T>(
    String path, {
    dynamic data,
    Map<String, dynamic>? queryParameters,
  }) {
    return _request(
      () => _dio.patch<T>(path, data: data, queryParameters: queryParameters),
    );
  }

  Future<Response<T>> delete<T>(
    String path, {
    Map<String, dynamic>? queryParameters,
  }) {
    return _request(
      () => _dio.delete<T>(path, queryParameters: queryParameters),
    );
  }
}

final apiServiceProvider = Provider<ApiService>((ref) {
  final dio = ref.watch(dioProvider);
  return ApiService(dio);
});
