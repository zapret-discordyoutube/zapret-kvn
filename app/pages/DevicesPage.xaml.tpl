<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <ScrollViewer><StackPanel Margin="36,12,36,24">
    <PageHeader Title="Устройства" Sub="Телефон и компьютер управляют VPN друг друга в домашней сети"/>
    <Row Icon="E8D7" Title="Разрешить управлять этим компьютером" Desc="Добавленные устройства могут включать и выключать здесь VPN, менять сервер, включать раздачу и точку доступа"><Toggle Bind="Devices.Allow" AutomationProperties.Name="Разрешить управлять этим компьютером"/></Row>
    <Border Style="{StaticResource Card}" Padding="20,16" Margin="0,12,0,0" Visibility="{Vis Devices.Comparing}">
      <StackPanel Spacing="8"><TextBlock Text="{Binding Devices.PairTitle}" Style="{StaticResource Section}" Margin="0"/><TextBlock Text="{Binding Devices.PairDigits}" FontSize="40" FontWeight="SemiBold"/><TextBlock Text="{Binding Devices.PairNote}" Style="{StaticResource Muted}" TextWrapping="Wrap"/>
        <StackPanel Orientation="Horizontal" Spacing="8"><Button Style="{StaticResource PrimaryButton}" Content="Цифры совпадают" Command="{Binding Devices.ConfirmCmd}" IsEnabled="{Binding Devices.PairUnanswered}"/><Button Content="Отмена" Command="{Binding Devices.RejectCmd}"/></StackPanel></StackPanel>
    </Border>
    <Grid ColumnSpacing="12" Margin="0,12,0,0">
      <Grid.ColumnDefinitions><ColumnDefinition Width="3*"/><ColumnDefinition Width="2*"/></Grid.ColumnDefinitions>
      <StackPanel Spacing="12">
        <Border Style="{StaticResource Card}" Padding="20,16"><StackPanel><TextBlock Text="Мои устройства" Style="{StaticResource Section}" Margin="0,0,0,8"/>
          <TextBlock Text="Пока ни одного. Откройте Zapret KVN на телефоне и добавьте его справа: по QR-коду или поиском в сети" Style="{StaticResource Muted}" TextWrapping="Wrap" Visibility="{Vis Devices.NoPeers}"/>
          <ItemsControl ItemsSource="{Binding Devices.Peers}"><ItemsControl.ItemTemplate><DataTemplate>
            <Grid ColumnSpacing="8" Margin="0,4"><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
              <Button Command="{Binding Pick}" HorizontalAlignment="Stretch" HorizontalContentAlignment="Stretch" VerticalContentAlignment="Stretch" Padding="0" CornerRadius="8" AutomationProperties.Name="{Binding Name}">
                <Grid><Border CornerRadius="8" BorderThickness="2" BorderBrush="{ThemeResource AccentFillColorDefaultBrush}" Visibility="{Vis Picked}"/>
                  <Grid ColumnSpacing="12" Padding="14,10"><Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
                    <FontIcon Glyph="{Binding Glyph}" FontSize="22" VerticalAlignment="Center"/><StackPanel Grid.Column="1"><TextBlock Text="{Binding Name}" FontWeight="SemiBold" TextWrapping="Wrap"/><TextBlock Text="{Binding Detail}" Style="{StaticResource Muted}" TextWrapping="Wrap"/></StackPanel>
                    <Icon Grid.Column="2" Glyph="E73E" Size="16" Foreground="{ThemeResource SystemFillColorSuccessBrush}" VerticalAlignment="Center" Visibility="{Vis Online}"/></Grid></Grid>
              </Button><Button Grid.Column="1" Content="Забыть" Command="{Binding Forget}" VerticalAlignment="Center"/></Grid>
          </DataTemplate></ItemsControl.ItemTemplate></ItemsControl></StackPanel></Border>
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
      <StackPanel Grid.Column="1" Spacing="12">
        <Border Style="{StaticResource Card}" Padding="20,16"><StackPanel Spacing="8"><TextBlock Text="Добавить устройство" Style="{StaticResource Section}" Margin="0"/>
          <StackPanel Spacing="8" Visibility="{Vis Devices.InviteHidden}"><TextBlock Text="На телефоне: Zapret KVN, «Устройства», «Сканировать QR-код»" Style="{StaticResource Muted}" TextWrapping="Wrap"/><Button Style="{StaticResource PrimaryButton}" Content="Показать QR-код" Command="{Binding Devices.InviteCmd}" HorizontalAlignment="Stretch"/></StackPanel>
          <StackPanel Spacing="8" Visibility="{Vis Devices.InviteVisible}"><Border Background="White" CornerRadius="8" HorizontalAlignment="Center"><Image Source="{Binding Devices.InvitePng, Converter={StaticResource PngImage}}" Width="240" Height="240" Stretch="Uniform"/></Border><TextBlock Text="Код действует 5 минут и подходит одному устройству. Не показывайте его посторонним" Style="{StaticResource Muted}" TextWrapping="Wrap"/><Button Content="Готово" Command="{Binding Devices.HideInviteCmd}" HorizontalAlignment="Stretch"/></StackPanel>
          <Button Content="Найти в домашней сети" Command="{Binding Devices.FindCmd}" IsEnabled="{Binding Devices.NotFinding}" HorizontalAlignment="Stretch"/>
          <TextBlock Text="{Binding Devices.FindNote}" Style="{StaticResource Muted}" TextWrapping="Wrap" Visibility="{Vis Devices.HasFindNote}"/>
          <ItemsControl ItemsSource="{Binding Devices.Found}"><ItemsControl.ItemTemplate><DataTemplate>
            <Grid ColumnSpacing="10" Margin="0,4"><Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions><FontIcon Glyph="{Binding Glyph}" FontSize="18" VerticalAlignment="Center"/><StackPanel Grid.Column="1"><TextBlock Text="{Binding Name}" TextWrapping="Wrap"/><TextBlock Text="{Binding Detail}" Style="{StaticResource Muted}"/></StackPanel><Button Grid.Column="2" Content="Добавить" Command="{Binding Pair}" VerticalAlignment="Center"/></Grid>
          </DataTemplate></ItemsControl.ItemTemplate></ItemsControl></StackPanel></Border>
        <Border Style="{StaticResource Card}" Padding="20,16"><StackPanel Spacing="8"><TextBlock Text="Точка доступа Wi-Fi" Style="{StaticResource Section}" Margin="0"/>
          <TextBlock Text="{Binding Devices.HotspotWhy}" Style="{StaticResource Muted}" TextWrapping="Wrap" Visibility="{Vis Devices.HotspotImpossible}"/>
          <StackPanel Spacing="8" Visibility="{Vis Devices.HotspotPossible}"><TextBlock Text="{Binding Devices.HotspotNote}" Style="{StaticResource Muted}" TextWrapping="Wrap"/><Button Content="{Binding Devices.HotspotButton}" Command="{Binding Devices.HotspotCmd}" IsEnabled="{Binding Devices.HotspotIdle}" HorizontalAlignment="Stretch"/></StackPanel>
          <StackPanel Spacing="8" Visibility="{Vis Devices.HotspotOn}"><Border Background="White" CornerRadius="8" HorizontalAlignment="Center"><Image Source="{Binding Devices.WifiPng, Converter={StaticResource PngImage}}" Width="200" Height="200" Stretch="Uniform"/></Border>
            <TextBlock Text="Наведите камеру телефона на код или введите вручную" Style="{StaticResource Muted}" TextWrapping="Wrap"/><TextBlock Text="{Binding Devices.HotspotName}" FontSize="18" FontWeight="SemiBold" IsTextSelectionEnabled="True" TextWrapping="Wrap"/><TextBlock Text="{Binding Devices.HotspotPassword}" FontSize="18" FontWeight="SemiBold" IsTextSelectionEnabled="True" TextWrapping="Wrap"/></StackPanel>
        </StackPanel></Border>
      </StackPanel>
    </Grid>
  </StackPanel></ScrollViewer>
</UserControl>
