<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <ScrollViewer><StackPanel Margin="36,12,36,24">
    <PageHeader Title="Раздать VPN" Sub="Другие устройства дома пользуются VPN этого компьютера"><TextBlock Text="Раздача" VerticalAlignment="Center" Margin="0,0,12,0"/><Toggle Bind="Share.On" AutomationProperties.Name="Раздача VPN"/></PageHeader>
    <TextBlock Text="Что подключаем?" Style="{StaticResource Section}" Margin="0,0,0,8"/>
    <Grid ColumnSpacing="10">
      <Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="*"/><ColumnDefinition Width="*"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
      <Button Grid.Column="0" Command="{Binding Share.PickCmd}" CommandParameter="phone" HorizontalAlignment="Stretch" VerticalAlignment="Stretch" HorizontalContentAlignment="Stretch" VerticalContentAlignment="Stretch" Padding="0" CornerRadius="8" AutomationProperties.Name="Телефон на Android">
        <Grid><Border CornerRadius="8" BorderThickness="2" BorderBrush="{ThemeResource AccentFillColorDefaultBrush}" Visibility="{Vis Share.IsPhone}"/>
          <StackPanel Padding="16,14"><Icon Glyph="E8EA" Size="26" HorizontalAlignment="Left"/><TextBlock Text="Телефон на Android" FontWeight="SemiBold" Margin="0,10,0,2" TextWrapping="Wrap"/><TextBlock Text="По QR-коду, через Zapret KVN" Style="{StaticResource Muted}" TextWrapping="Wrap"/></StackPanel></Grid>
      </Button>
      <Button Grid.Column="1" Command="{Binding Share.PickCmd}" CommandParameter="iphone" HorizontalAlignment="Stretch" VerticalAlignment="Stretch" HorizontalContentAlignment="Stretch" VerticalContentAlignment="Stretch" Padding="0" CornerRadius="8" AutomationProperties.Name="iPhone или iPad">
        <Grid><Border CornerRadius="8" BorderThickness="2" BorderBrush="{ThemeResource AccentFillColorDefaultBrush}" Visibility="{Vis Share.IsIPhone}"/>
          <StackPanel Padding="16,14"><Icon Glyph="E70A" Size="26" HorizontalAlignment="Left"/><TextBlock Text="iPhone или iPad" FontWeight="SemiBold" Margin="0,10,0,2" TextWrapping="Wrap"/><TextBlock Text="Прокси в настройках Wi-Fi" Style="{StaticResource Muted}" TextWrapping="Wrap"/></StackPanel></Grid>
      </Button>
      <Button Grid.Column="2" Command="{Binding Share.PickCmd}" CommandParameter="computer" HorizontalAlignment="Stretch" VerticalAlignment="Stretch" HorizontalContentAlignment="Stretch" VerticalContentAlignment="Stretch" Padding="0" CornerRadius="8" AutomationProperties.Name="Компьютер">
        <Grid><Border CornerRadius="8" BorderThickness="2" BorderBrush="{ThemeResource AccentFillColorDefaultBrush}" Visibility="{Vis Share.IsComputer}"/>
          <StackPanel Padding="16,14"><Icon Glyph="E7F8" Size="26" HorizontalAlignment="Left"/><TextBlock Text="Компьютер" FontWeight="SemiBold" Margin="0,10,0,2" TextWrapping="Wrap"/><TextBlock Text="Второй ПК, ноутбук, браузер" Style="{StaticResource Muted}" TextWrapping="Wrap"/></StackPanel></Grid>
      </Button>
      <Button Grid.Column="3" Command="{Binding Share.PickCmd}" CommandParameter="tv" HorizontalAlignment="Stretch" VerticalAlignment="Stretch" HorizontalContentAlignment="Stretch" VerticalContentAlignment="Stretch" Padding="0" CornerRadius="8" AutomationProperties.Name="Телевизор или приставка">
        <Grid><Border CornerRadius="8" BorderThickness="2" BorderBrush="{ThemeResource AccentFillColorDefaultBrush}" Visibility="{Vis Share.IsTv}"/>
          <StackPanel Padding="16,14"><Icon Glyph="E7F4" Size="26" HorizontalAlignment="Left"/><TextBlock Text="Телевизор или приставка" FontWeight="SemiBold" Margin="0,10,0,2" TextWrapping="Wrap"/><TextBlock Text="И консоль: PlayStation, Xbox, Switch" Style="{StaticResource Muted}" TextWrapping="Wrap"/></StackPanel></Grid>
      </Button>
    </Grid>
    <Border Style="{StaticResource RowCard}" Margin="0,12,0,0" Visibility="{Vis Share.HasObstacle}"><Grid ColumnSpacing="14"><Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions><Icon Glyph="E7BA" Size="18" Foreground="{ThemeResource SystemFillColorCautionBrush}" VerticalAlignment="Center"/><TextBlock Grid.Column="1" Text="{Binding Share.Obstacle}" TextWrapping="Wrap" VerticalAlignment="Center"/></Grid></Border>
    <Border Style="{StaticResource RowCard}" Margin="0,12,0,0" Visibility="{Vis Share.NeedsReconnect}"><Grid ColumnSpacing="14"><Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions><Icon Glyph="E72C" Size="18" VerticalAlignment="Center"/><TextBlock Grid.Column="1" Text="Раздача заработает после переподключения: VPN прервётся на пару секунд" TextWrapping="Wrap" VerticalAlignment="Center"/><Button Grid.Column="2" Content="Переподключить" Command="{Binding Share.ReconnectCmd}"/></Grid></Border>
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
          <StackPanel Visibility="{Vis Share.IsPhone}">
            <TextBlock Text="Телефоны" Style="{StaticResource Section}" Margin="0,0,0,6"/>
            <TextBlock Text="{Binding PhonesHint}" Style="{StaticResource Muted}" TextWrapping="Wrap" Margin="0,0,0,10"/>
            <Button Style="{StaticResource PrimaryButton}" Content="Добавить телефон" Command="{Binding AddPhoneCmd}" HorizontalAlignment="Stretch"/>
            <StackPanel Visibility="{Vis PhoneQrVisible}" Margin="0,14,0,0" Spacing="8">
              <Border Background="White" CornerRadius="8" HorizontalAlignment="Center"><Image Source="{Binding PhoneQrPng, Converter={StaticResource PngImage}}" Width="240" Height="240" Stretch="Uniform"/></Border>
              <TextBlock Text="{Binding PhoneQrNote}" Style="{StaticResource Muted}" TextWrapping="Wrap"/>
              <TextBlock Text="Код открывает доступ к VPN этого компьютера: не показывайте его посторонним" Style="{StaticResource Muted}" TextWrapping="Wrap"/>
              <StackPanel Orientation="Horizontal" Spacing="8"><Button Content="Скопировать ссылку" Command="{Binding CopyPhoneLinkCmd}"/><Button Content="Готово" Command="{Binding HidePhoneQrCmd}"/></StackPanel>
            </StackPanel>
            <ItemsControl ItemsSource="{Binding PhoneRows}" Margin="0,12,0,0"><ItemsControl.ItemTemplate><DataTemplate>
              <Grid ColumnSpacing="8" Margin="0,4"><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions><StackPanel VerticalAlignment="Center"><TextBlock Text="{Binding Name}"/><TextBlock Text="{Binding Detail}" Style="{StaticResource Muted}"/></StackPanel><Button Grid.Column="1" Content="QR-код" Command="{Binding ShowQr}"/><Button Grid.Column="2" Content="Удалить" Command="{Binding Remove}"/></Grid>
            </DataTemplate></ItemsControl.ItemTemplate></ItemsControl>
          </StackPanel>
          <StackPanel Visibility="{Vis Share.ShowHotspot}">
            <TextBlock Text="Точка доступа" Style="{StaticResource Section}" Margin="0,0,0,6"/>
            <TextBlock Text="{Binding Share.HotspotNote}" Style="{StaticResource Muted}" TextWrapping="Wrap" Margin="0,0,0,10"/>
            <Button Style="{StaticResource PrimaryButton}" Content="{Binding Share.HotspotButton}" Command="{Binding Share.HotspotCmd}" IsEnabled="{Binding Share.HotspotIdle}" HorizontalAlignment="Stretch" Margin="0,0,0,8"/>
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
          <Button Content="Сменить пароль" Command="{Binding Share.NewPasswordCmd}" Margin="0,8,0,0" Visibility="{Vis Share.ShowNewPassword}"/>
        </StackPanel>
      </Border>
    </Grid>
    <TextBlock Text="Подключённые устройства" Style="{StaticResource Section}" Margin="0,18,0,8"/>
    <Border Style="{StaticResource Card}" Padding="16,10">
      <Grid>
        <ItemsControl ItemsSource="{Binding Share.Devices}"><ItemsControl.ItemTemplate><DataTemplate>
          <Grid Margin="0,6" ColumnSpacing="12"><Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="180"/><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
            <Icon Glyph="E73E" Size="16" Foreground="{ThemeResource SystemFillColorSuccessBrush}" VerticalAlignment="Center" Visibility="{Vis Live}"/><TextBlock Grid.Column="1" Text="{Binding Name}" FontWeight="SemiBold" VerticalAlignment="Center"/><TextBlock Grid.Column="2" Text="{Binding Detail}" Style="{StaticResource Muted}" VerticalAlignment="Center"/><TextBlock Grid.Column="3" Text="{Binding State}" VerticalAlignment="Center"/></Grid>
        </DataTemplate></ItemsControl.ItemTemplate></ItemsControl>
        <TextBlock Text="Пока никого. Устройство появится здесь само, как только откроет через VPN первый сайт" Style="{StaticResource Muted}" TextWrapping="Wrap" Margin="0,8" Visibility="{Vis Share.NoDevices}"/>
      </Grid>
    </Border>
    <TextBlock Text="Для устройств, которые не умеют вводить пароль" Style="{StaticResource Section}" Margin="0,18,0,8"/>
    <Row Icon="E785" Title="Без пароля в домашней сети" Desc="Выключено: устройствам нужен логин и пароль. Включено: любое устройство вашей домашней сети пользуется VPN этого компьютера без пароля. Не включайте в чужой сети: в гостинице, кафе, общежитии"><Toggle Bind="Share.Open" AutomationProperties.Name="Без пароля в домашней сети"/></Row>
  </StackPanel></ScrollViewer>
</UserControl>
