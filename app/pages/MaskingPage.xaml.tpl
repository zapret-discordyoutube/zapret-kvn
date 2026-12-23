<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <ScrollViewer VerticalScrollBarVisibility="Auto"><StackPanel Margin="36,12,36,28">
    <PageHeader Title="Маскировка" Sub="Меняет вид соединения с VPN-сервером для систем фильтрации">
      <Button Content="Подобрать для текущего сервера" Command="{Binding Masking.TuneCmd}" Padding="16,6"/>
    </PageHeader>
    <Border Style="{StaticResource Card}" Padding="18,14" Margin="0,0,0,14">
      <Grid><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
        <StackPanel><TextBlock Text="Маскировка" FontSize="16" FontWeight="SemiBold"/><TextBlock Text="{Binding Masking.Summary}" Style="{StaticResource Muted}" Margin="0,4,0,0" TextWrapping="Wrap"/></StackPanel>
        <Toggle Bind="Masking.Enabled" Grid.Column="1" VerticalAlignment="Center"/>
      </Grid>
    </Border>
    <TextBlock Text="Пока выключена, всё как раньше. Выбор меняет копию сервера в момент подключения, сохранённые серверы не трогаются. Изменение переподключает VPN." Style="{StaticResource Muted}" TextWrapping="Wrap" Margin="2,0,0,14"/>
    <TextBlock Text="WireGuard и AmneziaWG" Style="{StaticResource Section}" Margin="2,0,0,8"/>
    <Row Icon="E968" Title="Мусорные и сигнатурные пакеты" Desc="Перед рукопожатием уходят пакеты, похожие на DNS, и немного мусора. Работает и с обычным WireGuard"><ComboBox ItemsSource="{Binding Masking.WgChoices}" DisplayMemberPath="Title" SelectedValuePath="Id" SelectedValue="{Binding Masking.WgChoice, Mode=TwoWay}" Width="220"/></Row>
    <TextBlock Text="VLESS, VMess и Trojan (Xray)" Style="{StaticResource Section}"/>
    <Row Icon="E8F1" Title="Mux" Desc="Меньше рукопожатий подряд. QUIC в mux отклоняется: приложения перейдут на TCP"><Toggle Bind="Masking.Mux"/></Row>
    <Row Icon="E895" Title="XHTTP: смена соединений" Desc="Короткие соединения против заморозки после ~16-30 КБ, долгие — против частых рукопожатий"><ComboBox ItemsSource="{Binding Masking.XmuxChoices}" DisplayMemberPath="Title" SelectedValuePath="Id" SelectedValue="{Binding Masking.XmuxChoice, Mode=TwoWay}" Width="220"/></Row>
    <Row Icon="E8C6" Title="Фрагментация TLS (Xray), эксперимент" Desc="Против блокировки по имени сайта, не против заморозки соединения"><Toggle Bind="Masking.XrayFragment"/></Row>
    <Row Icon="E71C" Title="Пакеты-обманки, эксперимент" Desc="Обманка уходит через драйвер WinDivert, и Zapret тогда не трогает пакеты этого сервера. Беспорядок теряет начало первого пакета по пути"><ComboBox ItemsSource="{Binding Masking.DesyncChoices}" DisplayMemberPath="Title" SelectedValuePath="Id" SelectedValue="{Binding Masking.DesyncChoice, Mode=TwoWay}" Width="220"/></Row>
    <TextBlock Text="Остальные протоколы (sing-box)" Style="{StaticResource Section}"/>
    <Row Icon="E8C6" Title="Фрагментация TLS (AnyTLS, HTTP, ShadowTLS), эксперимент" Desc="Для протоколов sing-box; на REALITY не действует. Для VLESS, VMess и Trojan есть фрагментация Xray"><Toggle Bind="Masking.SingboxFragment"/></Row>
    <TextBlock Text="Hysteria2: маскировка задаётся в самой ссылке (obfs salamander). NaiveProxy: настраивать нечего, соединение и так выглядит как обычный Chrome." Style="{StaticResource Muted}" TextWrapping="Wrap" Margin="2,0,0,14"/>
    <TextBlock Text="Все числа" Style="{StaticResource Section}"/>
    <Row Icon="E70F" Title="Свои значения" Desc="Все числа общего набора в формате приложения для Android. Для отдельного сервера выбор делается в списке серверов или подбором"><Button Content="Изменить" Command="{Binding Masking.EditCustomCmd}" Padding="16,6"/></Row>
  </StackPanel></ScrollViewer>
</UserControl>
