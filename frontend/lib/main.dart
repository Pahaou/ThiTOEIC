import 'dart:async';
import 'dart:convert';

import 'package:flutter/material.dart';
import 'package:http/http.dart' as http;

const apiBase = String.fromEnvironment(
  'API_BASE_URL',
  defaultValue: 'http://10.0.2.2:44311',
);
const indigo = Color(0xff4f46e5);
const orange = Color(0xffea580c);

void main() => runApp(const ToeicApp());

/// Số giây chờ trước lần thử nộp lại thứ [attempt] (từ 1): 1, 2, 4, 8 rồi giữ 10.
int retryDelay(int attempt) => attempt > 4 ? 10 : 1 << (attempt - 1);

class ApiException implements Exception {
  final int? statusCode; // null: lỗi mạng, không nhận được response
  final String message;
  ApiException(this.statusCode, this.message);
  @override
  String toString() => message;
}

class Api {
  String? token;
  Uri uri(String path) => Uri.parse('$apiBase$path');
  Future<dynamic> post(
    String path,
    Map<String, dynamic> body, {
    bool auth = true,
  }) =>
      send(() => http.post(
            uri(path),
            headers: {
              'Content-Type': 'application/json',
              if (auth && token != null) 'Authorization': 'Bearer $token',
            },
            body: jsonEncode(body),
          ));

  Future<dynamic> get(String path) => send(() => http.get(
        uri(path),
        headers: {'Authorization': 'Bearer $token'},
      ));

  Future<dynamic> send(Future<http.Response> Function() request) async {
    final http.Response response;
    try {
      response = await request();
    } on http.ClientException catch (e) {
      // package:http gói SocketException vào ClientException
      throw ApiException(null, 'Không kết nối được máy chủ (${e.message}).');
    }
    dynamic data = {};
    try {
      if (response.body.isNotEmpty) data = jsonDecode(response.body);
    } on FormatException {
      // Trang lỗi HTML (vd. 502 từ proxy): vẫn báo theo statusCode
    }
    if (response.statusCode < 200 ||
        response.statusCode >= 300 ||
        data['success'] == false) {
      throw ApiException(
        response.statusCode,
        data['error']?['message'] ??
            'Lỗi kết nối máy chủ (${response.statusCode}).',
      );
    }
    return data['result'] ?? data;
  }
}

class ToeicApp extends StatefulWidget {
  const ToeicApp({super.key});
  @override
  State<ToeicApp> createState() => _ToeicAppState();
}

class _ToeicAppState extends State<ToeicApp> {
  final api = Api();
  String page = 'login', error = '';
  bool busy = false;
  List<dynamic> exams = [], questions = [];
  Map<String, dynamic>? attempt;
  int index = 0, correct = 0, wrong = 0, skipped = 0;
  DateTime? deadline;
  Duration serverClockOffset = Duration.zero;
  Timer? clock;
  Duration remaining = const Duration(minutes: 75);
  // Nộp tự động khi hết giờ: số lần đã thử (hiển thị), số giây (tick) còn lại tới lần thử tiếp,
  // và số lần lỗi liên tiếp tính từ lần đặt lại lịch (đưa vào retryDelay)
  int submitTries = 0, nextTryIn = 0, retryAttempt = 0;
  bool submitRejected = false; // server trả 4xx khi nộp: dừng thử lại
  final user = TextEditingController(), password = TextEditingController();

  @override
  void initState() {
    super.initState();
  }

  @override
  void dispose() {
    clock?.cancel();
    user.dispose();
    password.dispose();
    super.dispose();
  }

  Future<void> login() async {
    await run(() async {
      final r = await api.post(
          '/api/TokenAuth/Authenticate',
          {
            'userNameOrEmailAddress': user.text.trim(),
            'password': password.text,
            'rememberClient': true,
          },
          auth: false);
      api.token = r['accessToken'];
      await loadExams();
      setState(() => page = 'exams');
    });
  }

  Future<void> loadExams() async {
    final r = await api.get('/api/services/app/studentExam/GetPublishedExams');
    exams = r is List ? r : [];
  }

  Future<void> start(int examId) async {
    await run(() async {
      Future<Map<String, dynamic>> startExam() async =>
          Map<String, dynamic>.from(
            await api.post(
                '/api/services/app/studentExam/Start?examId=$examId', {}),
          );

      try {
        attempt = await startExam();
      } catch (e) {
        if (!e.toString().contains('Không tìm thấy đề thi đã xuất bản'))
          rethrow;
        await loadExams();
        if (!exams.any((exam) => exam['id'] == examId)) {
          throw Exception(
              'Đề thi không còn được xuất bản. Danh sách đã được cập nhật.');
        }
        attempt = await startExam();
      }
      questions = List<dynamic>.from(attempt!['questions'] ?? []);
      index = 0;
      deadline = DateTime.parse(attempt!['deadlineAt']).toLocal();
      final serverNow = DateTime.parse(attempt!['serverNow']).toUtc();
      serverClockOffset = serverNow.difference(DateTime.now().toUtc());
      if (attempt!['submitted'] == true) {
        // Bài đã nộp (thường do quá giờ khi mở lại): chỉ hiện kết quả, không chạy timer
        showResult(attempt!, timeout: !deadline!.isAfter(serverNow));
        return;
      }
      // Tính ngay theo giờ server, không dùng giá trị còn sót của lượt thi trước
      remaining = deadline!.difference(serverNow);
      submitTries = nextTryIn = retryAttempt = 0;
      submitRejected = false;
      _tick();
      setState(() => page = 'part5');
    });
  }

  void _tick() {
    clock?.cancel();
    clock = Timer.periodic(const Duration(seconds: 1), (_) {
      if (deadline == null) return;
      final d = deadline!.difference(DateTime.now().add(serverClockOffset));
      if (d <= Duration.zero) {
        // Giữ timer tới khi nộp thành công; busy chặn gửi trùng khi đang nộp
        if (mounted) setState(() => remaining = Duration.zero);
        if (!busy) {
          if (nextTryIn > 0) nextTryIn--;
          if (nextTryIn == 0) submit(auto: true);
        }
      } else if (mounted) {
        setState(() => remaining = d);
      }
    });
  }

  String get partPage => ((questions.isNotEmpty
                  ? (questions[index]['part'] as num?)?.toInt()
                  : 5) ??
              5) ==
          5
      ? 'part5'
      : ((questions[index]['part'] as num?)?.toInt() == 6 ? 'part6' : 'part7');
  Future<void> choose(int? id) async {
    if (attempt == null) return;
    if (remaining <= Duration.zero) {
      setState(() => error = 'Hết giờ');
      return;
    }
    final q = questions[index];
    setState(() => q['selectedOptionId'] = id);
    try {
      await api.post('/api/services/app/studentExam/SaveAnswer',
          {'attemptQuestionId': q['attemptQuestionId'], 'optionId': id});
    } catch (e) {
      setState(() => error = e.toString());
    }
  }

  Future<void> submit({bool auto = false}) async {
    if (attempt == null || attempt!['submitted'] == true) return;
    // Hết giờ: rời màn câu hỏi ngay; nộp lỗi thì ở lại trang hết giờ với nút thử lại
    if (auto) setState(() => page = 'timeout');
    await run(() async {
      try {
        final r = Map<String, dynamic>.from(
          await api.post('/api/services/app/studentExam/Submit',
              {'attemptId': attempt!['id']}),
        );
        clock?.cancel();
        showResult(r, timeout: auto);
      } catch (e) {
        // run() bắt lại lỗi được ném tiếp và gán error (kèm setState)
        final code = e is ApiException ? e.statusCode : null;
        if (code == 401) {
          clock?.cancel();
          api.token = null;
          attempt = null;
          page = 'login';
          throw ApiException(
              401, 'Phiên đăng nhập đã hết hạn, vui lòng đăng nhập lại');
        }
        if (auto && (code == null || code >= 500)) {
          submitTries++; // mạng/5xx: thử lại theo lịch giãn cách
          nextTryIn = retryDelay(++retryAttempt);
        } else if (auto) {
          clock?.cancel(); // 4xx: server từ chối, thử lại vô ích
          submitRejected = true;
        }
        rethrow;
      }
    });
  }

  void retrySubmit() {
    retryAttempt = 0; // đặt lại lịch: lỗi tiếp thì chờ retryDelay(1) = 1s
    submit(auto: true);
  }

  void showResult(Map<String, dynamic> r, {required bool timeout}) {
    attempt!['submitted'] = true;
    correct = r['correctCount'] ?? 0;
    wrong = r['wrongCount'] ?? 0;
    skipped = r['skippedCount'] ?? 0;
    setState(() => page = timeout ? 'timeout' : 'result');
  }

  Future<void> run(Future<void> Function() action) async {
    // Không xóa error trước khi chạy: chỉ xóa khi thành công, lỗi mới thì ghi đè (tránh nhấp nháy)
    setState(() => busy = true);
    try {
      await action();
      if (mounted) setState(() => error = '');
    } catch (e) {
      setState(() => error = e.toString().replaceFirst('Exception: ', ''));
    } finally {
      if (mounted) setState(() => busy = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    return MaterialApp(
      title: 'TOEIC Reading',
      debugShowCheckedModeBanner: false,
      theme: ThemeData(
        colorScheme: ColorScheme.fromSeed(seedColor: indigo, primary: indigo),
        scaffoldBackgroundColor: const Color(0xffeef2ff),
        useMaterial3: true,
        fontFamily: 'Roboto',
      ),
      home: Scaffold(
        body: SafeArea(
          child: page == 'login'
              ? loginPage()
              : page == 'exams'
                  ? examPage()
                  : attempt == null
                      ? loginPage()
                      : page == 'questionList'
                          ? questionListPage()
                          : page == 'warning'
                              ? warningPage()
                              : page == 'timeout'
                                  ? resultPage(timeout: true)
                                  : page == 'result'
                                      ? resultPage()
                                      : questionPage(),
        ),
      ),
    );
  }

  Widget loginPage() => Center(
        child: SingleChildScrollView(
          padding: const EdgeInsets.all(24),
          child: Column(
            mainAxisSize: MainAxisSize.min,
            children: [
              brand(),
              const SizedBox(height: 24),
              card(
                Column(
                  children: [
                    TextField(
                      controller: user,
                      decoration: const InputDecoration(
                        labelText: 'Mã sinh viên hoặc email',
                        prefixIcon: Icon(Icons.badge_outlined),
                      ),
                    ),
                    const SizedBox(height: 12),
                    TextField(
                      controller: password,
                      obscureText: true,
                      decoration: const InputDecoration(
                        labelText: 'Mật khẩu',
                        prefixIcon: Icon(Icons.lock_outline),
                      ),
                    ),
                    const SizedBox(height: 20),
                    button('Đăng nhập', login),
                  ],
                ),
              ),
              feedback(),
            ],
          ),
        ),
      );
  Widget examPage() => Column(
        children: [
          header('Danh sách đề thi'),
          Expanded(
            child: RefreshIndicator(
              onRefresh: () async => run(loadExams),
              child: ListView(
                padding: const EdgeInsets.all(16),
                children: [
                  Text(
                    'Chọn đề thi bạn muốn làm',
                    style: Theme.of(context).textTheme.titleMedium,
                  ),
                  const SizedBox(height: 12),
                  if (exams.isEmpty)
                    card(Column(children: [
                      const Icon(Icons.menu_book_outlined,
                          color: indigo, size: 42),
                      const SizedBox(height: 12),
                      const Text('Chưa có đề thi được xuất bản',
                          style: TextStyle(
                              fontSize: 18, fontWeight: FontWeight.bold),
                          textAlign: TextAlign.center),
                      const SizedBox(height: 8),
                      const Text(
                          'Giảng viên cần import và xuất bản đề thi trước khi đề xuất hiện ở đây.',
                          textAlign: TextAlign.center),
                      const SizedBox(height: 12),
                      OutlinedButton.icon(
                          onPressed: () => run(loadExams),
                          icon: const Icon(Icons.refresh),
                          label: const Text('Tải lại danh sách')),
                    ])),
                  ...exams.map(
                    (e) => card(
                      Column(
                        crossAxisAlignment: CrossAxisAlignment.start,
                        children: [
                          Text(
                            e['title'] ?? '',
                            style: const TextStyle(
                              fontSize: 18,
                              fontWeight: FontWeight.bold,
                            ),
                          ),
                          const SizedBox(height: 12),
                          Row(
                            children: [
                              const Icon(Icons.schedule, size: 18),
                              const Text(' 75 phút'),
                              const SizedBox(width: 20),
                              const Icon(Icons.list_alt, size: 18),
                              Text(' ${e['questionCount']} câu'),
                            ],
                          ),
                          const SizedBox(height: 12),
                          button('Bắt đầu', () => start(e['id'])),
                        ],
                      ),
                    ),
                  ),
                ],
              ),
            ),
          ),
          feedback(),
        ],
      );
  Widget questionPage() {
    if (questions.isEmpty) return Center(child: feedback());
    final q = Map<String, dynamic>.from(questions[index]);
    final opts = List<dynamic>.from(q['options'] ?? []);
    final passages = List<dynamic>.from(q['passages'] ?? []);
    return Column(
      children: [
        header(
          'Làm bài Part ${q['part']}',
          action: IconButton(
            onPressed: () => setState(() => page = 'questionList'),
            icon: const Icon(Icons.grid_view),
          ),
        ),
        LinearProgressIndicator(
          value: (index + 1) / questions.length,
          color: indigo,
        ),
        Padding(
          padding: const EdgeInsets.all(16),
          child: Row(
            mainAxisAlignment: MainAxisAlignment.spaceBetween,
            children: [
              Text(
                'Câu ${index + 1}/${questions.length}',
                style: const TextStyle(fontWeight: FontWeight.bold),
              ),
              Text(
                '${remaining.inMinutes.toString().padLeft(2, '0')}:${(remaining.inSeconds % 60).toString().padLeft(2, '0')}',
                style: TextStyle(
                  color: remaining.inMinutes < 5 ? Colors.red : indigo,
                  fontWeight: FontWeight.bold,
                ),
              ),
            ],
          ),
        ),
        Expanded(
          child: ListView(
            padding: const EdgeInsets.symmetric(horizontal: 16),
            children: [
              ...passages.map(
                (x) => card(
                  Column(
                    crossAxisAlignment: CrossAxisAlignment.start,
                    children: [
                      Text(
                        x['content'] ?? '',
                        style: const TextStyle(height: 1.6),
                      ),
                      if ((x['imagePath'] ?? '').toString().isNotEmpty)
                        Image.network('$apiBase${x['imagePath']}'),
                    ],
                  ),
                ),
              ),
              card(
                Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    Text(
                      q['text'] ?? '',
                      style: const TextStyle(fontSize: 18, height: 1.5),
                    ),
                    const SizedBox(height: 12),
                    ...opts.map(
                      (o) => RadioListTile<int>(
                        value: o['id'],
                        groupValue: q['selectedOptionId'],
                        title: Text('${o['label']}. ${o['text']}'),
                        onChanged: choose,
                        contentPadding: EdgeInsets.zero,
                      ),
                    ),
                  ],
                ),
              ),
            ],
          ),
        ),
        Padding(
          padding: const EdgeInsets.all(12),
          child: Row(
            children: [
              Expanded(
                child: OutlinedButton.icon(
                  onPressed: index == 0 ? null : () => setState(() => index--),
                  icon: const Icon(Icons.chevron_left),
                  label: const Text('Câu trước'),
                ),
              ),
              const SizedBox(width: 8),
              Expanded(
                child: ElevatedButton.icon(
                  onPressed: index + 1 == questions.length
                      ? () => setState(() => page = 'warning')
                      : () => setState(() {
                            index++;
                            page = partPage;
                          }),
                  icon: Icon(
                    index + 1 == questions.length
                        ? Icons.check
                        : Icons.chevron_right,
                  ),
                  label: Text(
                    index + 1 == questions.length ? 'Nộp bài' : 'Câu sau',
                  ),
                ),
              ),
            ],
          ),
        ),
        feedback(),
      ],
    );
  }

  Widget questionListPage() => Column(
        children: [
          header('Danh sách 100 câu hỏi'),
          Expanded(
            child: GridView.builder(
              padding: const EdgeInsets.all(20),
              gridDelegate: const SliverGridDelegateWithFixedCrossAxisCount(
                crossAxisCount: 5,
                mainAxisSpacing: 10,
                crossAxisSpacing: 10,
              ),
              itemCount: questions.length,
              itemBuilder: (_, i) {
                final done = questions[i]['selectedOptionId'] != null;
                return FilledButton.tonal(
                  onPressed: () => setState(() {
                    index = i;
                    page = partPage;
                  }),
                  style: FilledButton.styleFrom(
                    backgroundColor:
                        done ? Colors.green.shade100 : Colors.white,
                  ),
                  child: Text('${i + 1}'),
                );
              },
            ),
          ),
          Padding(
            padding: const EdgeInsets.all(16),
            child: button(
              'Quay lại bài thi',
              () => setState(() => page = partPage),
            ),
          ),
        ],
      );
  Widget warningPage() {
    final unanswered =
        questions.where((q) => q['selectedOptionId'] == null).length;
    return Center(
      child: card(
        Column(
          mainAxisSize: MainAxisSize.min,
          children: [
            const Icon(Icons.warning_amber, size: 48, color: orange),
            const Text(
              'Xác nhận nộp bài',
              style: TextStyle(fontSize: 22, fontWeight: FontWeight.bold),
            ),
            Text(
              'Còn $unanswered câu chưa trả lời. Bạn có thể quay lại làm tiếp hoặc nộp bài.',
            ),
            const SizedBox(height: 16),
            button('Nộp bài', () => submit()),
            TextButton(
              onPressed: () => setState(() => page = partPage),
              child: const Text('Tiếp tục làm bài'),
            ),
          ],
        ),
      ),
    );
  }

  Widget resultPage({bool timeout = false}) => Center(
        child: card(
          Column(
            mainAxisSize: MainAxisSize.min,
            children: [
              Icon(
                timeout ? Icons.timer_off : Icons.emoji_events,
                size: 50,
                color: indigo,
              ),
              Text(
                attempt!['submitted'] != true
                    ? 'Hết giờ'
                    : timeout
                        ? 'Hết giờ, bài làm đã tự động nộp'
                        : 'Kết quả bài làm',
                textAlign: TextAlign.center,
                style:
                    const TextStyle(fontSize: 22, fontWeight: FontWeight.bold),
              ),
              const SizedBox(height: 16),
              // Chưa nộp được (lỗi mạng): timer vẫn tự thử lại, kèm nút cho sinh viên bấm
              if (attempt!['submitted'] != true && submitRejected)
                Text(error,
                    textAlign: TextAlign.center,
                    style: const TextStyle(color: Colors.red))
              else if (attempt!['submitted'] != true) ...[
                if (submitTries > 0)
                  Text(
                    'Chưa nộp được bài, đang thử lại lần $submitTries…',
                    textAlign: TextAlign.center,
                    style: const TextStyle(color: Colors.red),
                  ),
                const SizedBox(height: 12),
                button('Thử nộp lại', retrySubmit),
              ] else ...[
                Text(
                  '$correct đúng   •   $wrong sai   •   $skipped bỏ qua',
                  textAlign: TextAlign.center,
                ),
                Text(
                  '${questions.length - skipped}/${questions.length} câu đã trả lời',
                ),
                const SizedBox(height: 20),
                button('Về danh sách đề', () {
                  setState(() {
                    attempt = null;
                    page = 'exams';
                  });
                }),
              ],
            ],
          ),
        ),
      );
  Widget brand() => Column(
        children: [
          Container(
            width: 64,
            height: 64,
            decoration: BoxDecoration(
              color: indigo,
              borderRadius: BorderRadius.circular(16),
            ),
            child: const Icon(Icons.menu_book, color: Colors.white, size: 34),
          ),
          const SizedBox(height: 12),
          const Text(
            'TOEIC Reading',
            style: TextStyle(fontSize: 24, fontWeight: FontWeight.bold),
          ),
          const Text('Hệ thống luyện thi dành cho sinh viên'),
        ],
      );
  Widget header(String title, {Widget? action}) => Padding(
        padding: const EdgeInsets.all(16),
        child: Row(
          children: [
            Expanded(
              child: Text(
                title,
                style:
                    const TextStyle(fontSize: 20, fontWeight: FontWeight.bold),
              ),
            ),
            if (action != null) action,
          ],
        ),
      );
  Widget card(Widget child) => Container(
        width: double.infinity,
        margin: const EdgeInsets.only(bottom: 12),
        padding: const EdgeInsets.all(16),
        decoration: BoxDecoration(
          color: Colors.white,
          border: Border.all(color: const Color(0xffc7d2fe)),
          borderRadius: BorderRadius.circular(16),
        ),
        // Material trong suốt để RadioListTile vẽ hiệu ứng chạm trên nền trắng (tránh assertion ListTile)
        child: Material(type: MaterialType.transparency, child: child),
      );
  Widget button(String label, VoidCallback action) => SizedBox(
        width: double.infinity,
        height: 48,
        child: FilledButton(
          onPressed: busy ? null : action,
          style: FilledButton.styleFrom(
            backgroundColor: orange,
            foregroundColor: Colors.white,
          ),
          child: busy
              ? const SizedBox(
                  width: 20,
                  height: 20,
                  child: CircularProgressIndicator(strokeWidth: 2),
                )
              : Text(label),
        ),
      );
  Widget feedback() => error.isEmpty
      ? const SizedBox.shrink()
      : Padding(
          padding: const EdgeInsets.all(12),
          child: Text(error, style: const TextStyle(color: Colors.red)),
        );
}
