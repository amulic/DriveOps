import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_stripe/flutter_stripe.dart';
import 'package:driveops_mobile/app.dart';
import 'package:driveops_mobile/config/stripe_config.dart';
import 'package:driveops_mobile/services/cache_service.dart';

void main() async {
  WidgetsFlutterBinding.ensureInitialized();
  await CacheService().init();
  // The test publishable key is compiled in by default (see StripeConfig) and
  // can be overridden with --dart-define / --dart-define-from-file.
  if (StripeConfig.isConfigured) {
    Stripe.publishableKey = StripeConfig.publishableKey;
    await Stripe.instance.applySettings();
  } else {
    // Without it the PaymentSheet throws deep inside flutter_stripe - say so now.
    debugPrint(
      '==============================================================',
    );
    debugPrint('STRIPE_PUBLISHABLE_KEY not set - card payments will fail.');
    debugPrint('Rebuild with a pk_test_... publishable key.');
    debugPrint(
      '==============================================================',
    );
  }
  runApp(const ProviderScope(child: DriveOpsMobileApp()));
}
