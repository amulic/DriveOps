/// Stripe configuration for the mobile app.
///
/// The publishable key is not secret and ships with the build so the APK works
/// without a launcher-supplied dart-define. It can still be overridden at
/// compile time:
///
/// ```sh
/// flutter run --dart-define=STRIPE_PUBLISHABLE_KEY=pk_test_...
/// ```
///
/// `--dart-define-from-file=stripe_keys.json` remains supported for rotation.
class StripeConfig {
  static const String publishableKey = String.fromEnvironment(
    'STRIPE_PUBLISHABLE_KEY',
    defaultValue:
        'pk_test_51USM4ZLqUYfXRcRf5BzKopA801W17ALmGenGCurqfa0JaPw1UNsAC6aShRDckvfwIRDl3ONIe5eypgWYzWkpjI6100N6rPi1IS',
  );

  static bool get isConfigured => publishableKey.isNotEmpty;
}
