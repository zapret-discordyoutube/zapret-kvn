<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <ScrollViewer><StackPanel Margin="36,12,36,24">
    <PageHeader Title="Устройства" Sub="Телефон, телевизор и другие компьютеры: управление и VPN этого компьютера"/>
    <StackPanel Spacing="12" Margin="0,0,0,18" Visibility="{Vis Devices.HasAny}">
      <Border Style="{StaticResource Card}" Padding="20,16"><StackPanel><TextBlock Text="Подключённые устройства" Style="{StaticResource Section}" Margin="0,0,0,8"/>
          <ItemsControl ItemsSource="{Binding Devices.Peers}"><ItemsControl.ItemTemplate><DataTemplate>
            <Grid ColumnSpacing="8" Margin="0,4"><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
              <Button Command="{Binding Pick}" HorizontalAlignment="Stretch" HorizontalContentAlignment="Stretch" VerticalContentAlignment="Stretch" Padding="0" CornerRadius="8" AutomationProperties.Name="{Binding Name}">
                <Grid><Border CornerRadius="8" BorderThickness="2" BorderBrush="{ThemeResource AccentFillColorDefaultBrush}" Visibility="{Vis Picked}"/>
                  <Grid ColumnSpacing="12" Padding="14,10"><Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
                    <FontIcon Glyph="{Binding Glyph}" FontSize="22" VerticalAlignment="Center"/><StackPanel Grid.Column="1"><TextBlock Text="{Binding Name}" FontWeight="SemiBold" TextWrapping="Wrap"/><TextBlock Text="{Binding Detail}" Style="{StaticResource Muted}" TextWrapping="Wrap"/></StackPanel>
                    <Icon Grid.Column="2" Glyph="E73E" Size="16" Foreground="{ThemeResource SystemFillColorSuccessBrush}" VerticalAlignment="Center" Visibility="{Vis Online}"/></Grid></Grid>
              </Button><Button Grid.Column="1" Content="Забыть" Command="{Binding Forget}" VerticalAlignment="Center"/></Grid>
          </DataTemplate></ItemsControl.ItemTemplate></ItemsControl>
        <ItemsControl ItemsSource="{Binding Share.Devices}"><ItemsControl.ItemTemplate><DataTemplate>
          <Grid Margin="0,6" ColumnSpacing="12"><Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="180"/><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
            <Icon Glyph="E73E" Size="16" Foreground="{ThemeResource SystemFillColorSuccessBrush}" VerticalAlignment="Center" Visibility="{Vis Live}"/><TextBlock Grid.Column="1" Text="{Binding Name}" FontWeight="SemiBold" VerticalAlignment="Center"/><TextBlock Grid.Column="2" Text="{Binding Detail}" Style="{StaticResource Muted}" VerticalAlignment="Center"/><TextBlock Grid.Column="3" Text="{Binding State}" VerticalAlignment="Center"/></Grid>
        </DataTemplate></ItemsControl.ItemTemplate></ItemsControl>
      </StackPanel></Border>
    <Border Style="{StaticResource Card}" Padding="20,16" Visibility="{Vis Devices.HasRemote}"><StackPanel Spacing="10">
      <TextBlock Text="{Binding Devices.RemoteName}" Style="{StaticResource Section}" Margin="0"/>
      <Grid ColumnSpacing="12"><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
        <StackPanel><TextBlock Text="{Binding Devices.RemoteState}" FontSize="20" FontWeight="SemiBold" TextWrapping="Wrap"/><TextBlock Text="{Binding Devices.RemoteServer}" TextWrapping="Wrap"/><TextBlock Text="{Binding Devices.RemoteSpeed}" Style="{StaticResource Muted}"/></StackPanel>
        <Button Grid.Column="1" Style="{StaticResource PrimaryButton}" Content="{Binding Devices.RemoteButton}" Command="{Binding Devices.RemoteToggleCmd}" IsEnabled="{Binding Devices.RemoteReady}" VerticalAlignment="Center"/></Grid>
      <TextBlock Text="Управление запрещено: включите на этом устройстве «Разрешить управлять этим устройством»" Style="{StaticResource Muted}" TextWrapping="Wrap" Visibility="{Vis Devices.RemoteDenied}"/>
      <StackPanel Spacing="8" Visibility="{Vis Devices.RemoteAllowed}">
        <Grid ColumnSpacing="8"><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions><TextBox Text="{Binding Devices.Query, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}" Hint="Найти сервер" AutomationProperties.Name="Найти сервер"/><Button Grid.Column="1" Content="Проверить пинг" Command="{Binding Devices.RemotePingCmd}"/></Grid>
        <TextBlock Text="{Binding Devices.ServersNote}" Style="{StaticResource Muted}"/>
        <ListView ItemsSource="{Binding Devices.Servers}" SelectionMode="None" Height="380"><ListView.ItemTemplate><DataTemplate>
          <Grid ColumnSpacing="12" Padding="0,6"><Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
            <Image Source="{Binding Country, Converter={StaticResource FlagImage}}" Width="24" Height="18" VerticalAlignment="Center"/><StackPanel Grid.Column="1" VerticalAlignment="Center"><TextBlock Text="{Binding Name}" TextTrimming="CharacterEllipsis"/><TextBlock Text="{Binding Detail}" Style="{StaticResource Muted}" TextTrimming="CharacterEllipsis"/></StackPanel>
            <TextBlock Grid.Column="2" Text="{Binding PingText}" VerticalAlignment="Center"/><Grid Grid.Column="3" VerticalAlignment="Center"><Button Content="Выбрать" Command="{Binding Use}" Visibility="{NotVis Current}"/><TextBlock Text="Выбран" FontWeight="SemiBold" VerticalAlignment="Center" Visibility="{Vis Current}"/></Grid></Grid>
        </DataTemplate></ListView.ItemTemplate></ListView>
      </StackPanel></StackPanel></Border>
    </StackPanel>
    <TextBlock Text="Что подключаем?" Style="{StaticResource Section}" Margin="0,0,0,8"/>
    <Grid ColumnSpacing="10">
      <Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
      <Button Grid.Column="0" Command="{Binding Share.PickCmd}" CommandParameter="phone" HorizontalAlignment="Stretch" VerticalAlignment="Stretch" HorizontalContentAlignment="Stretch" VerticalContentAlignment="Stretch" Padding="0" CornerRadius="8" AutomationProperties.Name="Телефон или компьютер с Zapret KVN">
        <Grid><Border CornerRadius="8" BorderThickness="2" BorderBrush="{ThemeResource AccentFillColorDefaultBrush}" Visibility="{Vis Share.IsApp}"/>
          <StackPanel Padding="16,14"><Icon Glyph="E8EA" Size="26" HorizontalAlignment="Left"/><TextBlock Text="Телефон или компьютер с Zapret KVN" FontWeight="SemiBold" Margin="0,10,0,2" TextWrapping="Wrap"/><TextBlock Text="Один код: управление и VPN этого компьютера" Style="{StaticResource Muted}" TextWrapping="Wrap"/></StackPanel></Grid>
      </Button>
      <Button Grid.Column="1" Command="{Binding Share.PickCmd}" CommandParameter="other" HorizontalAlignment="Stretch" VerticalAlignment="Stretch" HorizontalContentAlignment="Stretch" VerticalContentAlignment="Stretch" Padding="0" CornerRadius="8" AutomationProperties.Name="Телевизор, приставка, iPhone">
        <Grid><Border CornerRadius="8" BorderThickness="2" BorderBrush="{ThemeResource AccentFillColorDefaultBrush}" Visibility="{Vis Share.IsOther}"/>
          <StackPanel Padding="16,14"><Icon Glyph="E7F4" Size="26" HorizontalAlignment="Left"/><TextBlock Text="Телевизор, приставка, iPhone" FontWeight="SemiBold" Margin="0,10,0,2" TextWrapping="Wrap"/><TextBlock Text="Устройство без Zapret KVN: по Wi-Fi этого компьютера или по адресу" Style="{StaticResource Muted}" TextWrapping="Wrap"/></StackPanel></Grid>
      </Button>
    </Grid>
    <Border Style="{StaticResource RowCard}" Margin="0,12,0,0" Visibility="{Vis Share.HasObstacle}"><Grid ColumnSpacing="14"><Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions><Icon Glyph="E7BA" Size="18" Foreground="{ThemeResource SystemFillColorCautionBrush}" VerticalAlignment="Center"/><TextBlock Grid.Column="1" Text="{Binding Share.Obstacle}" TextWrapping="Wrap" VerticalAlignment="Center"/><Button Grid.Column="2" Content="Включить режим TUN" Command="{Binding Share.TunCmd}" Visibility="{Vis Share.NeedsTun}"/></Grid></Border>
    <Border Style="{StaticResource RowCard}" Margin="0,12,0,0" Visibility="{Vis Share.NeedsReconnect}"><Grid ColumnSpacing="14"><Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions><Icon Glyph="E72C" Size="18" VerticalAlignment="Center"/><TextBlock Grid.Column="1" Text="Раздача заработает после переподключения: VPN прервётся на пару секунд" TextWrapping="Wrap" VerticalAlignment="Center"/><Button Grid.Column="2" Content="Переподключить" Command="{Binding Share.ReconnectCmd}"/></Grid></Border>
    <StackPanel Visibility="{Vis Share.ByAddress}" Margin="0,12,0,0" Spacing="8">
      <TextBlock Text="{Binding Share.AddressNote}" Style="{StaticResource Muted}" TextWrapping="Wrap"/>
      <Grid ColumnSpacing="10"><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="*"/><ColumnDefinition Width="*"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
        <Button Grid.Column="0" Command="{Binding Share.PickCmd}" CommandParameter="tv" HorizontalAlignment="Stretch" HorizontalContentAlignment="Stretch" VerticalContentAlignment="Stretch" Padding="0" CornerRadius="8" AutomationProperties.Name="Телевизор или приставка"><Grid><Border CornerRadius="8" BorderThickness="2" BorderBrush="{ThemeResource AccentFillColorDefaultBrush}" Visibility="{Vis Share.IsTv}"/><TextBlock Text="Телевизор или приставка" Padding="10,9" HorizontalAlignment="Center" TextWrapping="Wrap"/></Grid></Button>
        <Button Grid.Column="1" Command="{Binding Share.PickCmd}" CommandParameter="dns" HorizontalAlignment="Stretch" HorizontalContentAlignment="Stretch" VerticalContentAlignment="Stretch" Padding="0" CornerRadius="8" AutomationProperties.Name="Телевизор, где есть только DNS"><Grid><Border CornerRadius="8" BorderThickness="2" BorderBrush="{ThemeResource AccentFillColorDefaultBrush}" Visibility="{Vis Share.IsDns}"/><TextBlock Text="Телевизор, где есть только DNS" Padding="10,9" HorizontalAlignment="Center" TextWrapping="Wrap"/></Grid></Button>
        <Button Grid.Column="2" Command="{Binding Share.PickCmd}" CommandParameter="iphone" HorizontalAlignment="Stretch" HorizontalContentAlignment="Stretch" VerticalContentAlignment="Stretch" Padding="0" CornerRadius="8" AutomationProperties.Name="iPhone или iPad"><Grid><Border CornerRadius="8" BorderThickness="2" BorderBrush="{ThemeResource AccentFillColorDefaultBrush}" Visibility="{Vis Share.IsIPhone}"/><TextBlock Text="iPhone или iPad" Padding="10,9" HorizontalAlignment="Center" TextWrapping="Wrap"/></Grid></Button>
        <Button Grid.Column="3" Command="{Binding Share.PickCmd}" CommandParameter="computer" HorizontalAlignment="Stretch" HorizontalContentAlignment="Stretch" VerticalContentAlignment="Stretch" Padding="0" CornerRadius="8" AutomationProperties.Name="Компьютер или браузер"><Grid><Border CornerRadius="8" BorderThickness="2" BorderBrush="{ThemeResource AccentFillColorDefaultBrush}" Visibility="{Vis Share.IsComputer}"/><TextBlock Text="Компьютер или браузер" Padding="10,9" HorizontalAlignment="Center" TextWrapping="Wrap"/></Grid></Button>
      </Grid>
    </StackPanel>
    <Grid ColumnSpacing="12" Margin="0,12,0,0">
      <Grid.ColumnDefinitions><ColumnDefinition Width="3*"/><ColumnDefinition Width="2*"/></Grid.ColumnDefinitions>
      <Border Style="{StaticResource Card}" Padding="20,16">
        <StackPanel><TextBlock Text="Что сделать" Style="{StaticResource Section}" Margin="0,0,0,6"/>
          <ItemsControl ItemsSource="{Binding Share.Steps}"><ItemsControl.ItemTemplate><DataTemplate>
            <Grid Margin="0,7" ColumnSpacing="14"><Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
              <Border Width="28" Height="28" CornerRadius="14" Background="{ThemeResource AccentFillColorDefaultBrush}" VerticalAlignment="Top"><TextBlock Text="{Binding Number}" Foreground="{ThemeResource TextOnAccentFillColorPrimaryBrush}" FontWeight="SemiBold" HorizontalAlignment="Center" VerticalAlignment="Center"/></Border>
              <TextBlock Grid.Column="1" Text="{Binding Text}" TextWrapping="Wrap" VerticalAlignment="Center"/></Grid>
          </DataTemplate></ItemsControl.ItemTemplate></ItemsControl>
        </StackPanel>
      </Border>
      <Border Grid.Column="1" Style="{StaticResource Card}" Padding="20,16">
        <StackPanel>
          <StackPanel Visibility="{Vis Share.IsApp}" Spacing="8">
            <TextBlock Text="Код для устройства" Style="{StaticResource Section}" Margin="0"/>
            <Button Style="{StaticResource PrimaryButton}" Content="Показать QR-код" Command="{Binding Devices.InviteCmd}" HorizontalAlignment="Stretch" Visibility="{Vis Devices.InviteHidden}"/>
            <StackPanel Spacing="8" Visibility="{Vis Devices.InviteVisible}"><Border Background="White" CornerRadius="8" HorizontalAlignment="Center"><Image Source="{Binding Devices.InvitePng, Converter={StaticResource PngImage}}" Width="240" Height="240" Stretch="Uniform"/></Border><TextBlock Text="Код действует 5 минут и подходит одному устройству. Не показывайте его посторонним" Style="{StaticResource Muted}" TextWrapping="Wrap"/><Button Content="Готово" Command="{Binding Devices.HideInviteCmd}" HorizontalAlignment="Stretch"/></StackPanel>
            <TextBlock Text="Без камеры или для второго компьютера: найдите устройство в сети и сравните цифры на экранах" Style="{StaticResource Muted}" TextWrapping="Wrap"/>
            <Button Content="Найти в домашней сети" Command="{Binding Devices.FindCmd}" IsEnabled="{Binding Devices.NotFinding}" HorizontalAlignment="Stretch"/>
          <TextBlock Text="{Binding Devices.FindNote}" Style="{StaticResource Muted}" TextWrapping="Wrap" Visibility="{Vis Devices.HasFindNote}"/>
          <ItemsControl ItemsSource="{Binding Devices.Found}"><ItemsControl.ItemTemplate><DataTemplate>
            <Grid ColumnSpacing="10" Margin="0,4"><Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions><FontIcon Glyph="{Binding Glyph}" FontSize="18" VerticalAlignment="Center"/><StackPanel Grid.Column="1"><TextBlock Text="{Binding Name}" TextWrapping="Wrap"/><TextBlock Text="{Binding Detail}" Style="{StaticResource Muted}"/></StackPanel><Button Grid.Column="2" Content="Добавить" Command="{Binding Pair}" VerticalAlignment="Center"/></Grid>
          </DataTemplate></ItemsControl.ItemTemplate></ItemsControl>
          </StackPanel>
          <StackPanel Visibility="{Vis Share.IsWifi}" Spacing="8">
            <TextBlock Text="Wi-Fi этого компьютера" Style="{StaticResource Section}" Margin="0"/>
            <TextBlock Text="{Binding Share.HotspotNote}" Style="{StaticResource Muted}" TextWrapping="Wrap"/>
            <Button Style="{StaticResource PrimaryButton}" Content="{Binding Share.HotspotButton}" Command="{Binding Share.HotspotCmd}" IsEnabled="{Binding Share.HotspotIdle}" HorizontalAlignment="Stretch"/>
            <StackPanel Spacing="8" Visibility="{Vis Devices.HotspotOn}"><Border Background="White" CornerRadius="8" HorizontalAlignment="Center"><Image Source="{Binding Devices.WifiPng, Converter={StaticResource PngImage}}" Width="200" Height="200" Stretch="Uniform"/></Border><TextBlock Text="Наведите камеру телефона на код или введите вручную" Style="{StaticResource Muted}" TextWrapping="Wrap"/></StackPanel>
          </StackPanel>
          <TextBlock Text="Что вписать на устройстве" Style="{StaticResource Section}" Margin="0,0,0,6" Visibility="{Vis Share.HasFields}"/>
          <ItemsControl ItemsSource="{Binding Share.Fields}"><ItemsControl.ItemTemplate><DataTemplate>
            <Grid Margin="0,5" ColumnSpacing="8"><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
              <StackPanel><TextBlock Text="{Binding Label}" Style="{StaticResource Muted}"/><TextBlock Text="{Binding Value}" FontSize="18" FontWeight="SemiBold" IsTextSelectionEnabled="True" TextWrapping="Wrap"/></StackPanel>
              <Button Grid.Column="1" Command="{Binding Copy}" VerticalAlignment="Center" ToolTipService.ToolTip="Скопировать" AutomationProperties.Name="Скопировать"><Icon Glyph="E8C8" Size="14"/></Button></Grid>
          </DataTemplate></ItemsControl.ItemTemplate></ItemsControl>
          <TextBlock Text="{Binding Share.OtherAddresses}" Style="{StaticResource Muted}" TextWrapping="Wrap" Margin="0,6,0,0" Visibility="{Vis Share.HasOtherAddresses}"/>
          <TextBlock Text="{Binding Share.Missing}" Style="{StaticResource Muted}" TextWrapping="Wrap" Visibility="{Vis Share.HasMissing}"/>
          <Button Style="{StaticResource PrimaryButton}" Content="Включить доступ без пароля" Command="{Binding Share.OpenCmd}" HorizontalAlignment="Stretch" Margin="0,12,0,0" Visibility="{Vis Share.ShowOpenButton}"/>
          <Button Style="{StaticResource PrimaryButton}" Content="{Binding Share.DoorButton}" Command="{Binding Share.DoorCmd}" HorizontalAlignment="Stretch" Margin="0,12,0,0" Visibility="{Vis Share.IsDns}"/>
          <Button Style="{StaticResource PrimaryButton}" Content="Показать адрес и пароль" Command="{Binding Share.EnableCmd}" HorizontalAlignment="Stretch" Margin="0,12,0,0" Visibility="{Vis Share.ShowEnableButton}"/>
          <Button Content="Подключить по адресу, без Wi-Fi компьютера" Command="{Binding Share.PickCmd}" CommandParameter="tv" HorizontalAlignment="Stretch" Margin="0,12,0,0" Visibility="{Vis Share.IsWifi}"/>
          <Button Content="Подключить по Wi-Fi компьютера" Command="{Binding Share.PickCmd}" CommandParameter="wifi" HorizontalAlignment="Stretch" Margin="0,12,0,0" Visibility="{Vis Share.WifiInstead}"/>
        </StackPanel>
      </Border>
    </Grid>
    <Button Content="{Binding Devices.MoreButton}" Command="{Binding Devices.MoreCmd}" Margin="0,18,0,0"/>
    <StackPanel Visibility="{Vis Devices.MoreShown}" Margin="0,12,0,0">
      <Row Icon="E8D7" Title="Разрешить управлять этим компьютером" Desc="Добавленные устройства могут включать и выключать здесь VPN, менять сервер, включать раздачу и точку доступа"><Toggle Bind="Devices.Allow" AutomationProperties.Name="Разрешить управлять этим компьютером"/></Row>
      <Row Icon="E88A" Title="Раздача VPN в домашней сети" Desc="Включается сама, когда нужна устройству. Выключите, чтобы сразу закрыть VPN этого компьютера для всех, кроме точки доступа"><Toggle Bind="Share.On" AutomationProperties.Name="Раздача VPN в домашней сети"/></Row>
      <Row Icon="E785" Title="Без пароля в домашней сети" Desc="Любое устройство вашей домашней сети пользуется VPN этого компьютера без пароля. Не включайте в чужой сети: в гостинице, кафе, общежитии"><Toggle Bind="Share.Open" AutomationProperties.Name="Без пароля в домашней сети"/></Row>
      <Row Icon="E72E" Title="Пароль для устройств" Desc="Один логин и пароль на все устройства, которые подключены по адресу. После смены впишите новый на каждом"><Button Content="Сменить пароль" Command="{Binding Share.NewPasswordCmd}"/></Row>
      <Border Style="{StaticResource RowCard}" Visibility="{Vis HasPhones}"><StackPanel><TextBlock Text="Телефоны, добавленные старым кодом"/><TextBlock Text="Они выходят в интернет через этот компьютер, но управлять им не могут. Чтобы было и то и другое, добавьте телефон новым кодом" Style="{StaticResource Muted}" TextWrapping="Wrap"/>
        <ItemsControl ItemsSource="{Binding PhoneRows}" Margin="0,8,0,0"><ItemsControl.ItemTemplate><DataTemplate>
          <Grid ColumnSpacing="8" Margin="0,4"><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions><StackPanel VerticalAlignment="Center"><TextBlock Text="{Binding Name}"/><TextBlock Text="{Binding Detail}" Style="{StaticResource Muted}"/></StackPanel><Button Grid.Column="1" Content="Удалить" Command="{Binding Remove}"/></Grid>
        </DataTemplate></ItemsControl.ItemTemplate></ItemsControl></StackPanel></Border>
    </StackPanel>
  </StackPanel></ScrollViewer>
</UserControl>
