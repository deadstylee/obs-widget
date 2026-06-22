# obs-widget
Лёгкий локальный виджет для OBS, показывающий текущее воспроизведение в Windows (название, исполнитель, обложка, прогресс).

![](image_2026-06-22_14-56-49.png)

Кратко
- Считывает данные системного медиасервиса (Global System Media Sessions).
- Пишет объект window.obsData в файл C:\obs-widget\obs-data.js.
- obs-widget.html — готовый HTML/CSS/JS для использования как Browser Source в OBS.
- Автодетект паузы/воспроизведения при нестабильных статусах плеера.

Функции
- Название трека и исполнитель
- Обложка (thumbnail) с fallback на alternative-cover.jpg
- Плавный прогресс и автодетект паузы
- Логирование в C:\obs-widget\obs-debug.log
- Встроенный SVG-логотип (logo.svg)

Требования
- Windows 10/11
- .NET 10 SDK / Runtime
- OBS Studio (для подключения виджета)

Установка и сборка
1. Клонировать репозиторий:
   git clone https://github.com/deadstylee/obs-widget
2. Собрать и запустить в режиме разработки:
   dotnet build
   dotnet run --project obs-widget.csproj
3. Для релиза собрать единый файл (пример):
   dotnet publish -c Release -r win-x64 -p:PublishSingleFile=true

Подключение в OBS
1. Создайте источник типа "Browser".
2. Вставьте URL/путь: file:///C:/obs-widget/obs-widget.html
3. Рекомендуемый размер: ширина 760px, высота ~140px.
4. Включите/отключите кэш по необходимости в настройках источника.

Конфигурация
- Путь вывода: `C:\obs-widget` (можно изменить в Program.cs).
- Порог автодетекта паузы: `pauseDetectSeconds` в Program.cs (по умолчанию 2.0).

Отладка
- Логи: C:\obs-widget\obs-debug.log
- Если виджет показывает «Ничего не воспроизводится», проверьте права записи и работу медиаплеера.
