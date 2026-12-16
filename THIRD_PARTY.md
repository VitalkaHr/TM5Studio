# Авторы и сторонние компоненты

MemCore Engine разработан в проекте VitalkaHr/TM5Studio независимо от TestMem5. Исходный код находится в `src/MemCore`. Для сборки использованы [GCC 16.1.0 проекта GNU](https://gcc.gnu.org/), заголовки [MinGW-w64](https://www.mingw-w64.org/) и комплект [WinLibs от Brecht Sanders](https://winlibs.com/). Компилятор, его библиотеки времени выполнения и набор инструментов в поставку MemCore не входят. Программа использует системные библиотеки Windows Kernel32, Shell32 и Advapi32. Последняя нужна для проверки и включения имеющейся привилегии процесса в режиме AWE. Эти DLL предоставляет Microsoft в составе Windows.

TM5 Studio — независимый проект VitalkaHr. Указание авторства не заменяет лицензию. Файлы сторонних библиотек берутся из [релиза LibreHardwareMonitor 0.9.6](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/releases/tag/v0.9.6) без изменений. Для каждой библиотеки под MPL ниже приведена ссылка на соответствующий исходный код. Условия лицензии находятся в [MPL 2.0](licenses/MPL-2.0.txt).

| Компонент | Авторы и исходники | Условия |
|---|---|---|
| LibreHardwareMonitorLib 0.9.6 | [LibreHardwareMonitor contributors](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/tree/v0.9.6), на основе Open Hardware Monitor (Michael Möller и участники) | MPL 2.0, см. [уведомления проекта](licenses/LibreHardwareMonitor-NOTICES.txt) |
| BlackSharp.Core 1.0.7 | [Florian K. / Blacktempel](https://github.com/Blacktempel/BlackSharp/tree/c70b735c6cec123ee8a046ac4a0bc6c606f52cf0) | MPL 2.0 |
| DiskInfoToolkit 1.1.2 | [Florian K. / Blacktempel](https://github.com/Blacktempel/DiskInfoToolkit/tree/25319eae5781e75bcf141e844ceab2afe94d40ea) | MPL 2.0 |
| RAMSPDToolkit-NDD 1.4.2 | [Florian K. / Blacktempel](https://github.com/Blacktempel/RAMSPDToolkit/tree/3b47b960e0830fef344624ad5e389675d5f0a1ce) | MPL 2.0 |
| HidSharp 2.6.4 | [James F. Bellinger](https://www.nuget.org/packages/HidSharp/2.6.4) | [Apache 2.0](licenses/HidSharp.txt) |
| .NET 10, WPF, System.IO.Ports, System.Management | Microsoft, .NET Foundation и участники [dotnet/runtime](https://github.com/dotnet/runtime), [dotnet/wpf](https://github.com/dotnet/wpf) | [MIT](licenses/LICENSE.TXT), [Windows Desktop](licenses/WindowsDesktop-LICENSE.txt), [уведомления](licenses/THIRD-PARTY-NOTICES.TXT) |
| Mono.Posix.NETStandard 1.0.0 и MonoPosixHelper | [Microsoft и участники Mono](https://www.nuget.org/packages/Mono.Posix.NETStandard/1.0.0) | [Условия пакета](https://go.microsoft.com/fwlink/?linkid=869050) |

## Внешние компоненты

- TestMem5 0.12 — Serj. [TestMem5 0.13.1](https://github.com/CoolCmd/TestMem5) — версия CoolCmd. Разрешение на распространение не установлено. EXE, DLL и CFG исключены из Git и стандартного portable-пакета.
- [PawnIO](https://pawnio.eu/) — namazso и участники проекта. Необязательный системный драйвер, устанавливаемый владельцем ПК отдельно. Установщик и драйвер не входят в пакет.
- Драйверы видеокарт предоставляются производителями оборудования. Доступность датчиков зависит от прав, драйверов и конкретной машины.

Перед публикацией бинарных сборок проверяйте условия всех включённых компонентов и сохраняйте лицензионные уведомления.
