import 'package:dio/dio.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:driveops_mobile/services/exceptions.dart';

DioException _badResponse(int statusCode, dynamic data) {
  final options = RequestOptions(path: '/api/trip/test/claim');
  return DioException(
    requestOptions: options,
    type: DioExceptionType.badResponse,
    response: Response(
      requestOptions: options,
      statusCode: statusCode,
      data: data,
    ),
  );
}

void main() {
  test('server 400 message becomes a clean user-facing ApiException', () {
    final mapped = ApiException.fromDioError(
      _badResponse(400, {'message': 'No vehicle is assigned to you.'}),
    );

    expect(mapped.code, ApiErrorCode.validationError);
    expect(mapped.statusCode, 400);
    expect(mapped.message, 'No vehicle is assigned to you.');
    expect(mapped.toString(), 'No vehicle is assigned to you.');
    expect(mapped.toString(), isNot(contains('DioException')));
  });

  test('409 keeps conflict status and server payload', () {
    final mapped = ApiException.fromDioError(
      _badResponse(409, {
        'message': 'Trip is no longer available.',
        'code': 'gone',
      }),
    );

    expect(mapped.statusCode, 409);
    expect(mapped.message, 'Trip is no longer available.');
    expect(mapped.serverCode, 'gone');
  });

  test('unknown non-API errors never expose technical text', () {
    final message = userFacingErrorMessage(
      StateError('internal details'),
      fallback: 'Could not claim the trip.',
    );

    expect(message, 'Could not claim the trip.');
  });
}
