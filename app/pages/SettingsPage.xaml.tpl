<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <ScrollViewer VerticalScrollBarVisibility="Auto"><StackPanel Margin="36,12,36,28">
    <PageHeader Title="Настройки" Sub="Внешний вид, запуск и режим"/>
    <TextBlock Text="Внешний вид" Style="{StaticResource Section}" Margin="2,0,0,8"/>
    <Row Icon="E790" Title="Тема" Desc="Светлая, тёмная или как в системе"><ComboBox SelectedIndex="{Binding Cfg.ThemeIndex, Mode=TwoWay}" Width="190"><ComboBoxItem Content="Как в системе"/><ComboBoxItem Content="Светлая"/><ComboBoxItem Content="Тёмная"/></ComboBox></Row>
    <Row Icon="E790" Title="Цвет акцента" Desc="Как в Windows, или любой цвет на выбор: кнопки, переключатели, выделения"><StackPanel Orientation="Horizontal" Spacing="12" VerticalAlignment="Center"><Button x:Name="AccentBtn" Visibility="{Vis Cfg.AccentCustom}" Padding="12,6"><StackPanel Orientation="Horizontal" Spacing="8"><Border x:Name="AccentSwatch" Width="18" Height="18" CornerRadius="9"/><TextBlock Text="Выбрать цвет"/></StackPanel></Button><TextBlock Text="Как в системе" Style="{StaticResource Muted}" VerticalAlignment="Center"/><Toggle Bind="Cfg.AccentFollowsSystem"/></StackPanel></Row>
    <TextBlock Text="Запуск и поведение" Style="{StaticResource Section}"/>
    <Row Icon="E73F" Title="Запускать свёрнутым" Desc="Окно не показывается при старте"><Toggle Bind="Cfg.StartMinimized"/></Row>
    <Row Icon="E8BB" Title="Закрытие окна сворачивает в трей" Desc="Приложение продолжит работать в фоне"><Toggle Bind="Cfg.CloseToTray"/></Row>
    <Row Icon="EA8F" Title="Уведомления" Desc="Сообщения о подключении и ошибках, когда окно скрыто"><Toggle Bind="Cfg.Notifications"/></Row>
    <Row Icon="E8AF" Title="Подключаться при запуске" Desc="К последнему выбранному серверу"><Toggle Bind="Cfg.AutoConnect"/></Row>
    <Row Icon="E7E8" Title="Запускать вместе с Windows" Desc="Приложение стартует при входе в систему, свёрнутым в трей, без запроса прав"><Toggle Bind="Cfg.LaunchOnStartup"/></Row>
    <TextBlock Text="Подключение" Style="{StaticResource Section}"/>
    <Row Icon="E839" Title="Порты локального прокси" Desc="SOCKS5 (с HTTP на том же порту) и отдельный HTTP для программ, которые настраиваются вручную. Меняются при следующем подключении; занятый порт сдвигается на 2"><StackPanel Orientation="Horizontal" Spacing="10" VerticalAlignment="Center"><TextBlock Text="SOCKS5" Style="{StaticResource Muted}" VerticalAlignment="Center"/><NumberBox Value="{Binding Cfg.ProxySocksPort, Mode=TwoWay}" Minimum="1024" Maximum="65535" SpinButtonPlacementMode="Hidden" Width="90"/><TextBlock Text="HTTP" Style="{StaticResource Muted}" VerticalAlignment="Center" Margin="8,0,0,0"/><NumberBox Value="{Binding Cfg.ProxyHttpPort, Mode=TwoWay}" Minimum="1024" Maximum="65535" SpinButtonPlacementMode="Hidden" Width="90"/></StackPanel></Row>
    <Row Icon="E968" Title="Режим TUN" Desc="Включено: весь трафик системы идёт через туннель. Выключено: системный прокси"><Toggle Bind="Cfg.Tun"/></Row>
    <Row Icon="E839" Title="Прокси для устройств в сети" Desc="Приставка, телевизор или телефон без своего VPN подключаются к прокси этого компьютера. Открывается только для домашней сети"><Toggle Bind="Cfg.LanProxy"/></Row>
    <TextBlock Text="{Binding LanProxyHint}" Style="{StaticResource Muted}" Margin="46,0,0,10" TextWrapping="Wrap"/>
    <Row Icon="E774" Title="К серверу сначала по IPv6" Desc="Если у сети есть IPv6, соединение с сервером начинается с него и быстро откатывается на IPv4. Так обходится блокировка адреса IPv4"><Toggle Bind="Cfg.ServerIpv6First"/></Row>
    <Row Icon="E753" Title="Вход через WARP" Desc="Соединение с сервером идёт через Cloudflare WARP, и провайдер не видит адрес сервера. Нужен аккаунт WARP из подписки сервиса. Пинг и тест скорости отдельных серверов при этом не делаются, чтобы не показать адрес"><Toggle Bind="Cfg.WarpEntry"/></Row>
    <TextBlock Text="Автоматика" Style="{StaticResource Section}"/>
    <Row Icon="E72C" Title="Переподключаться самому" Desc="Если ядро упало или сменилась сеть, соединение поднимается заново. Главный выключатель всей автоматики"><Toggle Bind="Cfg.AutoReconnect"/></Row>
    <Row Icon="E702" Title="Перезапуск при смене сети" Desc="Другая точка Wi-Fi, кабель, мобильная сеть: туннель стартует заново на новой сети"><Toggle Bind="Cfg.ReconnectOnNetworkChange"/></Row>
    <Row Icon="E8AB" Title="Менять мёртвый сервер" Desc="Если сервер не отвечает и трафика нет, берётся следующий. Медленный сервер не меняется, выбранный вручную тоже"><Toggle Bind="Cfg.AutoSwitch"/></Row>
    <TextBlock Text="Подписки" Style="{StaticResource Section}"/>
    <Row Icon="E895" Title="Обновлять подписки сами" Desc="По сроку, который назначил провайдер (по умолчанию раз в сутки). Если прямой путь закрыт, через VPN"><Toggle Bind="Cfg.SubscriptionsAutoUpdate"/></Row>
    <Row Icon="E72C" Title="Проверять при запуске" Desc="Сразу после старта посмотреть, какие подписки пора обновить"><Toggle Bind="Cfg.SubscriptionsCheckOnStartup"/></Row>
    <Row Icon="E916" Title="Как часто смотреть" Desc="Как часто приложение проверяет, чей срок обновления подошёл"><ComboBox SelectedIndex="{Binding Cfg.SubscriptionsCheckIndex, Mode=TwoWay}" Width="190"><ComboBoxItem Content="Каждые 5 минут"/><ComboBoxItem Content="Каждые 15 минут"/><ComboBoxItem Content="Каждые 30 минут"/><ComboBoxItem Content="Каждый час"/><ComboBoxItem Content="Каждые 3 часа"/><ComboBoxItem Content="Каждые 6 часов"/><ComboBoxItem Content="Каждые 12 часов"/><ComboBoxItem Content="Раз в сутки"/></ComboBox></Row>
    <TextBlock Text="Обновления" Style="{StaticResource Section}"/>
    <Row Icon="E72D" Title="Делиться обновлениями с компьютерами в моей сети" Desc="Файлы текущей версии отдаются другим копиям программы в вашей частной сети: им не нужно качать их из интернета. Отдаётся только то, что есть в подписанном списке выпуска, и только своим по сети. В публичном Wi-Fi не работает"><Toggle Bind="Cfg.ShareUpdatesLan"/></Row>
    <Row Icon="E774" Title="Делиться обновлениями через интернет" Desc="Роутер откроет порт, и копии программы смогут брать у вас файлы, если сервер обновлений для них закрыт. Другие программы видят ваш адрес. Выключено, пока вы не включите. Список тех, кто подключался, на странице «Кто подключается»"><Toggle Bind="Cfg.ShareUpdatesInternet"/></Row>
    <TextBlock Text="Данные" Style="{StaticResource Section}"/>
    <Row Icon="E777" Title="Сбросить настройки" Desc="Вернуть значения по умолчанию. Серверы и подписки остаются"><Button Content="Сбросить" Command="{Binding ResetCmd}" Padding="16,6"/></Row>
  </StackPanel></ScrollViewer>
</UserControl>
