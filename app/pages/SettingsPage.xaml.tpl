<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <ScrollViewer VerticalScrollBarVisibility="Auto"><StackPanel Margin="36,12,36,28">
    <PageHeader Title="Настройки" Sub="Внешний вид, запуск и режим"/>
    <TextBlock Text="Внешний вид" Style="{StaticResource Section}" Margin="2,0,0,8"/>
    <Row Icon="E790" Title="Тема" Desc="Светлая, тёмная или как в системе"><ComboBox SelectedIndex="{Binding Cfg.ThemeIndex, Mode=TwoWay}" Width="190"><ComboBoxItem Content="Как в системе"/><ComboBoxItem Content="Светлая"/><ComboBoxItem Content="Тёмная"/></ComboBox></Row>
    <TextBlock Text="Запуск и поведение" Style="{StaticResource Section}"/>
    <Row Icon="E73F" Title="Запускать свёрнутым" Desc="Окно не показывается при старте"><Toggle Bind="Cfg.StartMinimized"/></Row>
    <Row Icon="E8BB" Title="Закрытие окна сворачивает в трей" Desc="Приложение продолжит работать в фоне"><Toggle Bind="Cfg.CloseToTray"/></Row>
    <Row Icon="EA8F" Title="Уведомления" Desc="Сообщения о подключении и ошибках, когда окно скрыто"><Toggle Bind="Cfg.Notifications"/></Row>
    <Row Icon="E8AF" Title="Подключаться при запуске" Desc="К последнему выбранному серверу"><Toggle Bind="Cfg.AutoConnect"/></Row>
    <TextBlock Text="Подключение" Style="{StaticResource Section}"/>
    <Row Icon="E968" Title="Режим TUN" Desc="Включено: весь трафик системы идёт через туннель. Выключено: системный прокси"><Toggle Bind="Cfg.Tun"/></Row>
    <TextBlock Text="Данные" Style="{StaticResource Section}"/>
    <Row Icon="E777" Title="Сбросить настройки" Desc="Вернуть значения по умолчанию. Серверы и подписки остаются"><Button Content="Сбросить" Command="{Binding ResetCmd}" Padding="16,6"/></Row>
  </StackPanel></ScrollViewer>
</UserControl>
