import 'package:flutter_test/flutter_test.dart';
import 'package:toeic_reading/main.dart';

void main() {
  testWidgets('shows the TOEIC Reading login screen', (tester) async {
    await tester.pumpWidget(const ToeicApp());
    expect(find.text('TOEIC Reading'), findsOneWidget);
    expect(find.text('Đăng nhập'), findsOneWidget);
  });
}
