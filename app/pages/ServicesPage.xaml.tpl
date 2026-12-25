<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <ScrollViewer x:Name="Scroll" VerticalScrollBarVisibility="Auto"><StackPanel Margin="36,12,36,28">
    <Grid Margin="0,0,0,10" ColumnSpacing="16"><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
      <TextBlock Text="Готовые настройки для сервисов и программ: каждый может идти через основной сервер, через свой отдельный сервер или напрямую, мимо VPN. Всё, что здесь не включено, идёт как обычно." Style="{StaticResource Muted}" VerticalAlignment="Center" TextWrapping="Wrap"/>
      <Button Grid.Column="1" Style="{StaticResource PrimaryButton}" Command="{Binding Services.AddAppCmd}" Padding="14,6" VerticalAlignment="Center" ToolTipService.ToolTip="Пустить любую программу через выбранный сервер, а остальное оставить на основном"><StackPanel Orientation="Horizontal" Spacing="8"><FontIcon Glyph="&#xE710;" FontSize="14"/><TextBlock Text="Добавить приложение"/></StackPanel></Button>
      <Button Grid.Column="2" Command="{Binding Services.TerminalCmd}" Padding="14,6" VerticalAlignment="Center" ToolTipService.ToolTip="PowerShell, из которого Codex CLI, Claude Code, Gemini CLI и другие консольные программы идут через VPN и в режиме «Прокси»"><StackPanel Orientation="Horizontal" Spacing="8"><FontIcon Glyph="&#xE756;" FontSize="14"/><TextBlock Text="Терминал через VPN"/></StackPanel></Button>
    </Grid>
    <TextBlock Text="Выбор записывается в конфиг sing-box (правила видны в «Маршрутизации»), выключение убирает ровно то, что записало приложение. У «своего сервера» «Авто» само выбирает лучший свободный сервер, закреплённый действует, пока отвечает; WireGuard и AmneziaWG для этого пока не подходят. В режиме «Прокси» программы, которые не смотрят на прокси Windows, идут через VPN, если запустить их кнопкой «Запустить через VPN» или после подключения при включённых переменных прокси." Style="{StaticResource Muted}" TextWrapping="Wrap" Margin="2,0,0,14"/>
    <ItemsControl ItemsSource="{Binding Services.Groups}">
      <ItemsControl.ItemTemplate><DataTemplate>
        <StackPanel Margin="0,0,0,8">
          <TextBlock Text="{Binding Title}" Style="{StaticResource Section}" Margin="2,4,0,8"/>
          <ItemsControl ItemsSource="{Binding Rows}">
            <ItemsControl.ItemTemplate><DataTemplate>
              <Border Style="{StaticResource Card}" Padding="18,12" Margin="0,0,0,8">
                <StackPanel Spacing="8">
                  <Grid ColumnSpacing="20">
                    <Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
                    <StackPanel VerticalAlignment="Center">
                      <TextBlock Text="{Binding Title}" FontSize="15" FontWeight="SemiBold"/>
                      <TextBlock Text="{Binding Covers}" Style="{StaticResource Muted}" FontSize="12" Margin="0,2,0,0" TextWrapping="Wrap"/>
                    </StackPanel>
                    <StackPanel Grid.Column="1" Orientation="Horizontal" VerticalAlignment="Center" Visibility="{Binding Enabled, Converter={StaticResource Vis}}">
                      <RadioButton GroupName="{Binding Id}" Content="Основной сервер" IsChecked="{Binding IsMain, Mode=TwoWay}" MinWidth="0" Margin="0,0,14,0"/>
                      <RadioButton GroupName="{Binding Id}" Content="Свой сервер" IsChecked="{Binding IsOwn, Mode=TwoWay}" MinWidth="0" Margin="0,0,14,0"/>
                      <RadioButton GroupName="{Binding Id}" Content="Напрямую" IsChecked="{Binding IsDirect, Mode=TwoWay}" MinWidth="0"/>
                    </StackPanel>
                    <ToggleSwitch Grid.Column="2" IsOn="{Binding Enabled, Mode=TwoWay}" OnContent="" OffContent="" MinWidth="0" VerticalAlignment="Center"/>
                  </Grid>
                  <Grid ColumnSpacing="12" Visibility="{Binding Enabled, Converter={StaticResource Vis}}">
                    <Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
                    <StackPanel Orientation="Horizontal" Spacing="8" VerticalAlignment="Center">
                      <StackPanel Orientation="Horizontal" Spacing="8" Visibility="{Binding PickVisible, Converter={StaticResource Vis}}">
                        <Border Width="24" Height="16" CornerRadius="3" BorderThickness="1" BorderBrush="#33808080" Visibility="{Binding HasServerFlag, Converter={StaticResource Vis}}" VerticalAlignment="Center"><Image Source="{Binding ServerCountry, Converter={StaticResource FlagImage}}" Stretch="UniformToFill"/></Border>
                        <TextBlock Text="{Binding ServerText}" VerticalAlignment="Center"/>
                        <Border Width="24" Height="16" CornerRadius="3" BorderThickness="1" BorderBrush="#33808080" Margin="6,0,0,0" Visibility="{Binding HasNowFlag, Converter={StaticResource Vis}}" VerticalAlignment="Center"><Image Source="{Binding NowCountry, Converter={StaticResource FlagImage}}" Stretch="UniformToFill"/></Border>
                        <TextBlock Text="{Binding NowText}" Foreground="#2EC27E" Visibility="{Binding HasNow, Converter={StaticResource Vis}}" VerticalAlignment="Center"/>
                        <ComboBox ItemsSource="{Binding Countries}" SelectedItem="{Binding Country, Mode=TwoWay}" MinWidth="170" Margin="6,0,0,0" VerticalAlignment="Center" ToolTipService.ToolTip="«Авто» выбирает лучший рабочий сервер только из этой страны">
                          <ComboBox.ItemTemplate><DataTemplate><StackPanel Orientation="Horizontal" Spacing="8"><Border Width="22" Height="15" CornerRadius="3" BorderThickness="1" BorderBrush="#33808080" Visibility="{Binding HasFlag, Converter={StaticResource Vis}}" VerticalAlignment="Center"><Image Source="{Binding Code, Converter={StaticResource FlagImage}}" Stretch="UniformToFill"/></Border><TextBlock Text="{Binding Title}" VerticalAlignment="Center"/></StackPanel></DataTemplate></ComboBox.ItemTemplate>
                        </ComboBox>
                        <Button Content="Выбрать сервер" Command="{Binding PickCmd}" Padding="12,4"/>
                        <Button Content="Авто" Command="{Binding AutoCmd}" Padding="12,4" Visibility="{Binding Pinned, Converter={StaticResource Vis}}"/>
                      </StackPanel>
                      <TextBlock Text="{Binding Note}" Style="{StaticResource Muted}" FontSize="12" TextWrapping="Wrap" VerticalAlignment="Center" Visibility="{Binding HasNote, Converter={StaticResource Vis}}"/>
                    </StackPanel>
                    <Button Grid.Column="1" Visibility="{Binding IsOwnApp, Converter={StaticResource Vis}}" Command="{Binding RemoveCmd}" Content="Убрать" Padding="12,4"/>
                    <Button Grid.Column="1" Visibility="{Binding CanLaunch, Converter={StaticResource Vis}}" Command="{Binding LaunchCmd}" Padding="12,4" ToolTipService.ToolTip="Программа запустится через VPN даже в режиме «Прокси»: и она, и её агенты (codex.exe и другие), которые не смотрят на прокси Windows"><StackPanel Orientation="Horizontal" Spacing="8"><FontIcon Glyph="&#xE768;" FontSize="12"/><TextBlock Text="Запустить через VPN"/></StackPanel></Button>
                  </Grid>
                </StackPanel>
              </Border>
            </DataTemplate></ItemsControl.ItemTemplate>
          </ItemsControl>
        </StackPanel>
      </DataTemplate></ItemsControl.ItemTemplate>
    </ItemsControl>
  </StackPanel></ScrollViewer>
</UserControl>
