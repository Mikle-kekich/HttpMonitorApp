using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace HttpMonitorApp
{
    public partial class MainWindow : Window
    {
        // ==========================================
        // ПЕРЕМЕННЫЕ
        // ==========================================
        // Сервер
        private HttpListener _listener;
        private bool _isServerRunning = false;
        private DateTime _serverStartTime;
        private List<string> _savedMessages = new List<string>();

        // Статистика и Логи
        private int _totalRequests = 0;
        private int _getRequests = 0;
        private int _postRequests = 0;
        private long _totalProcessingTimeMs = 0;
        private List<LogEntry> _allLogs = new List<LogEntry>();

        // График
        private DispatcherTimer _graphTimer;
        private List<int> _requestsHistory = new List<int>();
        private int _currentSecondRequests = 0;

        // Клиент
        private static readonly HttpClient _httpClient = new HttpClient();

        public MainWindow()
        {
            InitializeComponent();

            // Настройка таймера для обновления графика (каждую 1 секунду)
            _graphTimer = new DispatcherTimer();
            _graphTimer.Interval = TimeSpan.FromSeconds(1);
            _graphTimer.Tick += GraphTimer_Tick;
            _graphTimer.Start();
        }

        // ==========================================
        // 1. ЛОГИКА СЕРВЕРА (HttpListener)
        // ==========================================
        private async void StartServerButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isServerRunning)
            {
                StopServer();
                return;
            }

            string port = ServerPortTextBox.Text;
            _listener = new HttpListener();
            _listener.Prefixes.Add($"http://localhost:{port}/");

            try
            {
                _listener.Start();
                _isServerRunning = true;
                _serverStartTime = DateTime.Now;
                StartServerButton.Content = "Остановить сервер";
                LogToServerUI("Система", "Сервер запущен на порту " + port);

                // Запуск бесконечного цикла прослушивания в фоновом потоке
                _ = Task.Run(() => ListenForRequestsAsync());
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Ошибка запуска сервера: {ex.Message}");
            }
        }

        private async Task ListenForRequestsAsync()
        {
            while (_isServerRunning)
            {
                try
                {
                    // Ожидание входящего запроса
                    HttpListenerContext context = await _listener.GetContextAsync();

                    // Обработка запроса в отдельном потоке
                    _ = Task.Run(() => ProcessRequest(context));
                }
                catch (HttpListenerException)
                {
                    // Исключение возникает при плановой остановке listener'а
                }
            }
        }

        private void ProcessRequest(HttpListenerContext context)
        {
            Stopwatch sw = Stopwatch.StartNew();
            var request = context.Request;
            var response = context.Response;
            string method = request.HttpMethod;
            string responseString = "";
            int statusCode = 200;

            try
            {
                if (method == "GET")
                {
                    var state = new
                    {
                        Uptime = (DateTime.Now - _serverStartTime).ToString(),
                        TotalProcessed = _totalRequests,
                        Status = "Running"
                    };
                    responseString = JsonSerializer.Serialize(state);
                }
                else if (method == "POST")
                {
                    using (var reader = new StreamReader(request.InputStream, request.ContentEncoding))
                    {
                        string body = reader.ReadToEnd();
                        string uniqueId = Guid.NewGuid().ToString();
                        _savedMessages.Add(body);

                        responseString = JsonSerializer.Serialize(new { Id = uniqueId, Status = "Saved" });
                    }
                }
                else
                {
                    statusCode = 405; // Method Not Allowed
                    responseString = "Method Not Allowed";
                }
            }
            catch (Exception ex)
            {
                statusCode = 500;
                responseString = ex.Message;
            }

            // Отправка ответа клиенту
            byte[] buffer = Encoding.UTF8.GetBytes(responseString);
            response.StatusCode = statusCode;
            response.ContentType = "application/json";
            response.ContentLength64 = buffer.Length;
            response.OutputStream.Write(buffer, 0, buffer.Length);
            response.OutputStream.Close();

            sw.Stop();

            string logMessage = $"[{DateTime.Now:HH:mm:ss}] {method} {request.Url} | Status: {statusCode} | Time: {sw.ElapsedMilliseconds}ms";

            // Обновляем UI и статистику строго через Dispatcher, так как мы в фоновом потоке
            Dispatcher.Invoke(() =>
            {
                if (method == "GET") _getRequests++;
                if (method == "POST") _postRequests++;

                _totalRequests++;
                _totalProcessingTimeMs += sw.ElapsedMilliseconds;
                _currentSecondRequests++; // Увеличиваем счетчик для графика

                _allLogs.Add(new LogEntry { Method = method, Message = logMessage });
                SaveLogToFile(logMessage);

                RefreshLogsUI();
                ServerStatsTextBlock.Text = $"Запросов: {_totalRequests} (GET: {_getRequests}, POST: {_postRequests}) | Ср. время: {(_totalRequests > 0 ? _totalProcessingTimeMs / _totalRequests : 0)} мс";
            });
        }

        private void StopServer()
        {
            _isServerRunning = false;
            _listener.Stop();
            _listener.Close();
            StartServerButton.Content = "Запустить сервер";
            LogToServerUI("Система", "Сервер остановлен");
        }

        // ==========================================
        // 2. МОНИТОРИНГ, ЛОГИ И ГРАФИК
        // ==========================================
        private void LogToServerUI(string prefix, string message)
        {
            Dispatcher.Invoke(() =>
            {
                ServerLogsTextBox.AppendText($"[{DateTime.Now:HH:mm:ss}] [{prefix}] {message}\n");
                ServerLogsTextBox.ScrollToEnd();
            });
        }

        private void SaveLogToFile(string logMessage)
        {
            try
            {
                File.AppendAllText("logs.txt", logMessage + Environment.NewLine);
            }
            catch { /* Игнорируем блокировки файла */ }
        }

        private void LogFilterComboBox_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            RefreshLogsUI();
        }

        private void RefreshLogsUI()
        {
            if (LogFilterComboBox == null || ServerLogsTextBox == null) return;

            string filter = (LogFilterComboBox.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content.ToString();
            ServerLogsTextBox.Clear();

            var filteredLogs = _allLogs.Where(log => filter == "ВСЕ" || log.Method == filter);
            foreach (var log in filteredLogs)
            {
                ServerLogsTextBox.AppendText(log.Message + "\n");
            }
            ServerLogsTextBox.ScrollToEnd();
        }

        private void GraphTimer_Tick(object sender, EventArgs e)
        {
            if (!_isServerRunning) return;

            // Сохраняем количество запросов за прошедшую секунду и сбрасываем счетчик
            _requestsHistory.Add(_currentSecondRequests);
            _currentSecondRequests = 0;

            // Храним историю только за последние 30 секунд
            if (_requestsHistory.Count > 30)
            {
                _requestsHistory.RemoveAt(0);
            }

            DrawGraph();
        }

        private void DrawGraph()
        {
            LoadGraphCanvas.Children.Clear();
            if (_requestsHistory.Count == 0) return;

            double maxRequests = _requestsHistory.Max();
            if (maxRequests == 0) maxRequests = 1; // Защита от деления на ноль

            double canvasWidth = LoadGraphCanvas.ActualWidth;
            double canvasHeight = LoadGraphCanvas.ActualHeight;

            if (canvasWidth == 0 || canvasHeight == 0) return;

            double barWidth = canvasWidth / 30;

            for (int i = 0; i < _requestsHistory.Count; i++)
            {
                double barHeight = (_requestsHistory[i] / maxRequests) * canvasHeight;

                var rect = new System.Windows.Shapes.Rectangle
                {
                    Width = barWidth - 2,
                    Height = barHeight,
                    Fill = System.Windows.Media.Brushes.CornflowerBlue
                };

                System.Windows.Controls.Canvas.SetLeft(rect, i * barWidth);
                System.Windows.Controls.Canvas.SetTop(rect, canvasHeight - barHeight);

                LoadGraphCanvas.Children.Add(rect);
            }
        }

        // ==========================================
        // 3. ЛОГИКА КЛИЕНТА (HttpClient)
        // ==========================================
        private async void SendRequestButton_Click(object sender, RoutedEventArgs e)
        {
            string url = ClientUrlTextBox.Text;
            string method = (ClientMethodComboBox.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content.ToString();
            string body = ClientBodyTextBox.Text;

            ClientResponseTextBox.Text = "Отправка запроса...";
            SendRequestButton.IsEnabled = false;

            try
            {
                HttpResponseMessage response;
                if (method == "GET")
                {
                    response = await _httpClient.GetAsync(url);
                }
                else // POST
                {
                    var content = new StringContent(body, Encoding.UTF8, "application/json");
                    response = await _httpClient.PostAsync(url, content);
                }

                string responseData = await response.Content.ReadAsStringAsync();
                ClientResponseTextBox.Text = $"Статус: {(int)response.StatusCode} {response.ReasonPhrase}\n\nТело ответа:\n{responseData}";
            }
            catch (Exception ex)
            {
                ClientResponseTextBox.Text = $"Ошибка: {ex.Message}";
            }
            finally
            {
                SendRequestButton.IsEnabled = true;
            }
        }
    }

    public class LogEntry
    {
        public string Method { get; set; }
        public string Message { get; set; }
    }
}