import 'dart:convert';

import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:http/http.dart' as http;
import 'package:http/testing.dart';
import 'package:toeic_reading/main.dart';

http.Response ok(Object? result) => http.Response(
      jsonEncode({'success': true, 'result': result}),
      200,
      headers: {'content-type': 'application/json; charset=utf-8'},
    );

/// Lỗi theo định dạng ABP: {success: false, error: {message}}.
http.Response apiError(int status, String message) => http.Response(
      jsonEncode({
        'success': false,
        'error': {'message': message},
      }),
      status,
      headers: {'content-type': 'application/json; charset=utf-8'},
    );

/// Đăng nhập rồi bấm "Bắt đầu" với server giả; [start] là kết quả của API Start.
Future<void> loginAndStart(WidgetTester tester, Map<String, dynamic> start) async {
  await tester.pumpWidget(const ToeicApp());
  await tester.enterText(find.byType(TextField).first, 'sv');
  await tester.enterText(find.byType(TextField).last, 'pw');
  await tester.tap(find.text('Đăng nhập'));
  await tester.pump();
  await tester.pump();
  await tester.tap(find.text('Bắt đầu'));
  await tester.pump();
  await tester.pump();
}

final calls = <String>[];

MockClient server(Map<String, dynamic> start, http.Response Function() submit,
        {http.Response Function()? saveAnswer}) =>
    MockClient((request) async {
      final path = request.url.path;
      calls.add(path);
      if (path.endsWith('Authenticate')) return ok({'accessToken': 't'});
      if (path.endsWith('GetPublishedExams')) {
        return ok([
          {'id': 1, 'title': 'Đề 1', 'questionCount': 1},
        ]);
      }
      if (path.endsWith('Start')) return ok(start);
      // Như backend: SaveAnswerInput/SubmitInput đọc từ JSON body (sai/thiếu → 400 "Không tìm thấy")
      final q = request.body.isEmpty ? {} : jsonDecode(request.body) as Map;
      if (path.endsWith('Submit')) {
        if (q['attemptId'] != start['id']) return apiError(400, 'Không tìm thấy bài thi.');
        return submit();
      }
      if (path.endsWith('SaveAnswer')) {
        if (q['attemptQuestionId'] == null || !q.containsKey('optionId')) {
          return apiError(400, 'Không tìm thấy câu hỏi trong bài thi.');
        }
        return saveAnswer?.call() ?? ok(null);
      }
      return http.Response('{}', 404);
    });

void main() {
  final now = DateTime.now().toUtc();
  final question = {
    'attemptQuestionId': 1,
    'part': 5,
    'text': 'Câu hỏi',
    'options': [
      {'id': 10, 'label': 'A', 'text': 'a'},
    ],
  };

  testWidgets('mở lại bài đã hết giờ: hiện kết quả từ server, không chạy timer', (tester) async {
    var submits = 0;
    final start = {
      'id': 5,
      'submitted': true,
      'deadlineAt': now.subtract(const Duration(minutes: 1)).toIso8601String(),
      'serverNow': now.toIso8601String(),
      'correctCount': 3,
      'wrongCount': 2,
      'skippedCount': 95,
      'questions': [question],
    };
    await http.runWithClient(() async {
      await loginAndStart(tester, start);
      await tester.pump(const Duration(seconds: 3));
    }, () => server(start, () {
      submits++;
      return ok({});
    }));

    expect(find.text('Hết giờ, bài làm đã tự động nộp'), findsOneWidget);
    expect(find.text('3 đúng   •   2 sai   •   95 bỏ qua'), findsOneWidget);
    expect(submits, 0);
    // flutter_test báo lỗi nếu còn Timer chưa hủy khi test kết thúc
  });

  testWidgets('hết giờ mà lỗi mạng: trang hết giờ + nút thử lại, timer vẫn tự nộp lại', (tester) async {
    var submits = 0;
    final start = {
      'id': 5,
      'submitted': false,
      'deadlineAt': now.subtract(const Duration(seconds: 1)).toIso8601String(),
      'serverNow': now.toIso8601String(),
      'questions': [question],
    };
    await http.runWithClient(() async {
      await loginAndStart(tester, start);

      await tester.pump(const Duration(seconds: 1)); // tick 1: nộp lỗi mạng
      await tester.pump();
      expect(submits, 1);
      expect(find.text('Hết giờ'), findsOneWidget);
      expect(find.text('Câu hỏi'), findsNothing); // không kẹt ở màn câu hỏi
      expect(find.text('Chưa nộp được bài, đang thử lại lần 1…'), findsOneWidget);
      expect(find.text('Thử nộp lại'), findsOneWidget);

      await tester.pump(const Duration(seconds: 1)); // tick 2 (chờ 1s): timer chưa bị hủy, vẫn lỗi
      await tester.pump();
      expect(submits, 2);
      expect(find.text('Chưa nộp được bài, đang thử lại lần 2…'), findsOneWidget);

      await tester.tap(find.text('Thử nộp lại')); // lần 3: thành công
      await tester.pump();
      await tester.pump();
      expect(submits, 3);

      await tester.pump(const Duration(seconds: 3)); // đã hủy timer: không nộp thêm
    }, () => server(start, () {
      if (submits++ < 2) throw http.ClientException('offline');
      return ok({'correctCount': 1, 'wrongCount': 0, 'skippedCount': 0});
    }));

    expect(submits, 3);
    expect(find.text('Hết giờ, bài làm đã tự động nộp'), findsOneWidget);
    expect(find.text('1 đúng   •   0 sai   •   0 bỏ qua'), findsOneWidget);
  });

  testWidgets('mạng lỗi liên tục: thử lại giãn cách, không gọi Submit mỗi giây', (tester) async {
    var submits = 0;
    var online = false;
    final start = {
      'id': 5,
      'submitted': false,
      'deadlineAt': now.subtract(const Duration(seconds: 1)).toIso8601String(),
      'serverNow': now.toIso8601String(),
      'questions': [question],
    };
    await http.runWithClient(() async {
      await loginAndStart(tester, start);
      for (var i = 0; i < 5; i++) {
        await tester.pump(const Duration(seconds: 1));
        await tester.pump();
      }
      // Lịch: thử ở giây 1, chờ 1s → giây 2, chờ 2s → giây 4, chờ 4s (lần sau ở giây 8)
      expect(submits, 3);
      expect(find.text('Chưa nộp được bài, đang thử lại lần 3…'), findsOneWidget);

      await tester.tap(find.text('Thử nộp lại')); // gọi ngay, đặt lại lịch về 1s
      await tester.pump();
      await tester.pump();
      expect(submits, 4);
      expect(find.text('Chưa nộp được bài, đang thử lại lần 4…'), findsOneWidget);

      online = true;
      await tester.pump(const Duration(seconds: 1)); // chỉ chờ 1s (không phải 8s) rồi nộp được
      await tester.pump();
    }, () => server(start, () {
      submits++;
      if (!online) throw http.ClientException('offline');
      return ok({'correctCount': 0, 'wrongCount': 0, 'skippedCount': 1});
    }));

    expect(submits, 5);
    expect(find.text('Hết giờ, bài làm đã tự động nộp'), findsOneWidget);
  });

  test('retryDelay: 1, 2, 4, 8 rồi giữ 10 giây', () {
    expect([1, 2, 3, 4, 5, 6].map(retryDelay), [1, 2, 4, 8, 10, 10]);
  });

  testWidgets('SaveAnswer: gửi JSON body; bài đã nộp thì hiện lỗi của server', (tester) async {
    calls.clear();
    var saves = 0;
    final start = {
      'id': 5,
      'submitted': false,
      'deadlineAt': now.add(const Duration(hours: 1)).toIso8601String(),
      'serverNow': now.toIso8601String(),
      'questions': [
        {
          ...question,
          'options': [
            {'id': 10, 'label': 'A', 'text': 'a'},
            {'id': 11, 'label': 'B', 'text': 'b'},
          ],
        },
      ],
    };
    await http.runWithClient(() async {
      await loginAndStart(tester, start);
      await tester.tap(find.text('A. a')); // lần 1: server nhận đúng tham số, lưu được
      await tester.pump();
      await tester.pump();
      expect(find.textContaining('Không tìm thấy'), findsNothing);

      await tester.tap(find.text('B. b')); // lần 2: server báo bài đã nộp (400)
      await tester.pump();
      await tester.pump();
      expect(find.text('Bài thi đã hết giờ hoặc đã nộp.'), findsOneWidget);
      (tester.state(find.byType(ToeicApp)) as dynamic).clock?.cancel(); // còn 1 giờ: dừng timer để kết thúc test
    }, () => server(start, () => ok({}), saveAnswer: () {
      return saves++ == 0 ? ok(null) : apiError(400, 'Bài thi đã hết giờ hoặc đã nộp.');
    }));

    expect(saves, 2);
  });

  testWidgets('Submit trả 4xx (vd. 400 dữ liệu không hợp lệ): dừng thử lại, hiện message, không có nút', (tester) async {
    var submits = 0;
    final start = {
      'id': 5,
      'submitted': false,
      'deadlineAt': now.subtract(const Duration(seconds: 1)).toIso8601String(),
      'serverNow': now.toIso8601String(),
      'questions': [question],
    };
    await http.runWithClient(() async {
      await loginAndStart(tester, start);
      for (var i = 0; i < 12; i++) {
        await tester.pump(const Duration(seconds: 1));
        await tester.pump();
      }
    }, () => server(start, () {
      submits++;
      return apiError(400, 'Dữ liệu gửi lên không hợp lệ.');
    }));

    expect(submits, 1);
    expect(find.text('Dữ liệu gửi lên không hợp lệ.'), findsOneWidget);
    expect(find.text('Thử nộp lại'), findsNothing);
    expect(find.textContaining('đang thử lại'), findsNothing);
  });

  testWidgets('Submit trả 401: xóa token, về màn đăng nhập', (tester) async {
    var submits = 0;
    final start = {
      'id': 5,
      'submitted': false,
      'deadlineAt': now.subtract(const Duration(seconds: 1)).toIso8601String(),
      'serverNow': now.toIso8601String(),
      'questions': [question],
    };
    await http.runWithClient(() async {
      await loginAndStart(tester, start);
      await tester.pump(const Duration(seconds: 1));
      await tester.pump();
      await tester.pump(const Duration(seconds: 3)); // timer đã dừng: không nộp thêm
    }, () => server(start, () {
      submits++;
      return apiError(401, 'Current user did not login to the application!');
    }));

    expect(submits, 1);
    expect(find.text('Phiên đăng nhập đã hết hạn, vui lòng đăng nhập lại'), findsOneWidget);
    expect(find.text('Đăng nhập'), findsOneWidget);
    expect((tester.state(find.byType(ToeicApp)) as dynamic).api.token, isNull);
  });

  testWidgets('hết giờ thì chọn đáp án không gọi API', (tester) async {
    calls.clear();
    final start = {
      'id': 5,
      'submitted': false,
      'deadlineAt': now.subtract(const Duration(seconds: 1)).toIso8601String(),
      'serverNow': now.toIso8601String(),
      'questions': [question],
    };
    await http.runWithClient(() async {
      await loginAndStart(tester, start); // chưa tới tick đầu: vẫn ở màn câu hỏi
      await tester.tap(find.text('A. a'));
      await tester.pump();
      expect(find.text('Hết giờ'), findsOneWidget);
      // ignore: deprecated_member_use
      expect(tester.widget<RadioListTile<int>>(find.byType(RadioListTile<int>)).groupValue, isNull); // không chọn được

      await tester.pump(const Duration(seconds: 1)); // tick tự nộp, hủy timer
      await tester.pump();
    }, () => server(start, () => ok({})));

    expect(calls.where((p) => p.endsWith('SaveAnswer')), isEmpty);
  });
}
