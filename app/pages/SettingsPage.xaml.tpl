<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <ScrollViewer VerticalScrollBarVisibility="Auto"><StackPanel Margin="36,12,36,28">
    <PageHeader Title="Настройки" Sub="Внешний вид, запуск и сеть"/>
    <TextBlock Text="Внешний вид" Style="{StaticResource Section}" Margin="2,0,0,8"/>
    <Row Icon="E790" Title="Тема" Desc="Светлая, тёмная или как в системе"><ComboBox SelectedIndex="{Binding Cfg.ThemeIndex, Mode=TwoWay}" Width="190"><ComboBoxItem Content="Как в системе"/><ComboBoxItem Content="Светлая"/><ComboBoxItem Content="Тёмная"/></ComboBox></Row>
    <TextBlock Text="Запуск и поведение" Style="{StaticResource Section}"/>
    <Row Icon="E7E8" Title="Запускать вместе с Windows" Desc="Приложение стартует при входе в систему"><Toggle Bind="Cfg.AutoStart"/></Row>
    <Row Icon="E73F" Title="Запускать свёрнутым" Desc="Окно не показывается при старте"><Toggle Bind="Cfg.StartMinimized"/></Row>
    <Row Icon="E8BB" Title="Закрытие окна сворачивает в трей" Desc="Приложение продолжит работать в фоне"><Toggle Bind="Cfg.CloseToTray"/></Row>
    <Row Icon="EA8F" Title="Уведомления" Desc="Показывать сообщения о подключении и ошибках"><Toggle Bind="Cfg.Notifications"/></Row>
    <Row Icon="E8AF" Title="Подключаться при запуске" Desc="Использовать последний выбранный сервер"><Toggle Bind="Cfg.AutoConnect"/></Row>
    <TextBlock Text="Сеть" Style="{StaticResource Section}"/>
    <Row Icon="E968" Title="Стек TUN" Desc="gvisor надёжнее, system быстрее"><ComboBox SelectedIndex="{Binding Cfg.TunStackIndex, Mode=TwoWay}" Width="190"><ComboBoxItem Content="gvisor"/><ComboBoxItem Content="system"/><ComboBoxItem Content="mixed"/></ComboBox></Row>
    <Row Icon="E774" Title="DNS" Desc="Как приложение разрешает адреса"><ComboBox SelectedIndex="{Binding Cfg.DnsIndex, Mode=TwoWay}" Width="190"><ComboBoxItem Content="Через сервер"/><ComboBoxItem Content="DoH Cloudflare"/><ComboBoxItem Content="Системный"/></ComboBox></Row>
    <Row Icon="E9E9" Title="MTU" Desc="Размер пакета в TUN-адаптере"><TextBox Text="{Txt Cfg.Mtu}" Width="110"/></Row>
    <Row Icon="E895" Title="Обновление подписок" Desc="Как часто загружать списки серверов"><ComboBox SelectedIndex="{Binding Cfg.SubUpdateIndex, Mode=TwoWay}" Width="190"><ComboBoxItem Content="Вручную"/><ComboBoxItem Content="Каждые 6 часов"/><ComboBoxItem Content="Раз в сутки"/></ComboBox></Row>
    <TextBlock Text="Журнал и диагностика" Style="{StaticResource Section}"/>
    <Row Icon="E9D9" Title="Подробность журнала" Desc="Больше строк — больше диска"><ComboBox SelectedIndex="{Binding Cfg.LogLevelIndex, Mode=TwoWay}" Width="190"><ComboBoxItem Content="Только ошибки"/><ComboBoxItem Content="Обычная"/><ComboBoxItem Content="Подробная"/></ComboBox></Row>
    <Row Icon="E8A5" Title="Диагностический архив" Desc="Соберёт журнал и состояние для отправки в поддержку"><Button Content="Собрать" Command="{Binding DiagCmd}" Padding="16,6"/></Row>
    <Row Icon="E777" Title="Сбросить настройки" Desc="Вернуть значения по умолчанию"><Button Content="Сбросить" Command="{Binding ResetCmd}" Padding="16,6"/></Row>
  </StackPanel></ScrollViewer>
</UserControl>
