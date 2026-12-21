# TOEIC Reading Flutter app

## Run on the Android emulator

Start the backend host first from the `backend/TOEIC/10.2.0/aspnet-core` folder. Its development URL is `http://localhost:44311`; from the Android emulator, use `http://10.0.2.2:44311`.

```powershell
$env:Logging__EventLog__LogLevel__Default = 'None'
dotnet run --project src/TOEIC.Web.Host --no-launch-profile
```

```powershell
flutter pub get
flutter run -d emulator-5554 --dart-define=API_BASE_URL=http://10.0.2.2:44311
```

The app uses the existing ABP `TokenAuth/Authenticate` endpoint and the `StudentExamAppService` endpoints. The attempt deadline and server time come from the backend.

Run Flutter checks with:

```powershell
flutter analyze
flutter test
```
