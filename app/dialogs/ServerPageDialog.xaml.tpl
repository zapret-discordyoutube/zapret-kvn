<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" xmlns:ctl="using:Kvn.Ui.Controls">
  <ScrollViewer Tag="wide" VerticalScrollBarVisibility="Auto" HorizontalScrollBarVisibility="Disabled">
    <StackPanel Spacing="16" Margin="0,0,0,8">
      <Border Style="{StaticResource Card}" Padding="28,24">
        <Grid RowSpacing="22">
          <Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/></Grid.RowDefinitions>
          <Grid ColumnSpacing="24"><Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto" MinWidth="120" MaxWidth="300"/></Grid.ColumnDefinitions>
            <Border Width="92" Height="64" CornerRadius="10" VerticalAlignment="Top" Background="#22808080"><Image Source="{Brush FlagImage Server.Country}" Stretch="UniformToFill"/></Border>
            <StackPanel Grid.Column="1" Spacing="6" VerticalAlignment="Center">
              <TextBlock Text="{Binding Server.Name}" FontSize="26" FontWeight="SemiBold" TextTrimming="CharacterEllipsis"/>
              <TextBlock Text="{Binding Subtitle}" Style="{StaticResource Muted}" TextTrimming="CharacterEllipsis"/>
              <StackPanel Orientation="Horizontal" Spacing="8" Margin="0,4,0,0">
                <Border Style="{StaticResource Pill}"><TextBlock Text="{Binding Server.Proto}"/></Border>
                <Border Style="{StaticResource Pill}"><StackPanel Orientation="Horizontal" Spacing="6"><Icon Glyph="E774" Size="11"/><TextBlock Text="{Binding Server.Core}"/></StackPanel></Border>
                <Border Style="{StaticResource Pill}" Visibility="{Vis Server.IsCurrent}" Background="#332EC27E"><TextBlock Text="Подключено сейчас" Foreground="#2EC27E"/></Border>
                <Border Style="{StaticResource Pill}" Visibility="{Vis Server.IsDead}" Background="#33E5484D" ToolTipService.ToolTip="{Binding Server.DeadNote}"><TextBlock Text="Не подключается с этого компьютера" Foreground="#E5484D"/></Border>
                <Border Style="{StaticResource Pill}" Visibility="{Vis Server.HasServiceMark}" ToolTipService.ToolTip="{Binding Server.ServiceChecked}"><TextBlock Text="{Binding Server.ServiceState}" Foreground="{Brush PingBrush Server.ServiceStateKind}"/></Border>
              </StackPanel>
              <TextBlock Text="{Binding Server.NoteFull}" TextWrapping="Wrap" Margin="0,6,0,0" Visibility="{Vis Server.HasNoteFull}"/>
            </StackPanel>
            <StackPanel Grid.Column="2" HorizontalAlignment="Right" Spacing="2"><TextBlock Text="Задержка" Style="{StaticResource Muted}" HorizontalAlignment="Right"/><TextBlock Text="{Binding Server.PingBig}" FontSize="30" FontWeight="SemiBold" Foreground="{Brush PingBrush Server.PingKind}" HorizontalAlignment="Right"/><TextBlock Text="{Binding Server.PingWords}" Style="{StaticResource Muted}" HorizontalAlignment="Right" TextAlignment="Right" TextWrapping="Wrap"/><TextBlock Text="{Binding Server.SpeedText}" Style="{StaticResource Muted}" HorizontalAlignment="Right"/></StackPanel>
          </Grid>
          <StackPanel Grid.Row="1" Orientation="Horizontal" Spacing="10">
            <Button Style="{StaticResource PrimaryButton}" Command="{Binding ConnectCmd}" MinWidth="180" Padding="22,9"><StackPanel Orientation="Horizontal" Spacing="8"><Icon Glyph="E7E8" Size="14"/><TextBlock Text="{Binding ConnectText}"/></StackPanel></Button>
            <Button Command="{Binding PingCmd}" Padding="18,9"><StackPanel Orientation="Horizontal" Spacing="8"><Icon Glyph="E9D9" Size="14"/><TextBlock Text="Проверить пинг"/></StackPanel></Button>
            <Button Command="{Binding FavoriteCmd}" Padding="18,9" MinWidth="190"><StackPanel Orientation="Horizontal" Spacing="8"><FontIcon Glyph="{Binding FavoriteGlyph}" FontSize="14" Foreground="#F5A623"/><TextBlock Text="{Binding FavoriteText}"/></StackPanel></Button>
            <Button Command="{Binding CopyCmd}" Padding="18,9"><StackPanel Orientation="Horizontal" Spacing="8"><Icon Glyph="E8C8" Size="14"/><TextBlock Text="Копировать ссылку"/></StackPanel></Button>
            <Button Command="{Binding ComplainCmd}" Padding="18,9" Visibility="{Vis Server.Ours}"><StackPanel Orientation="Horizontal" Spacing="8"><Icon Glyph="E730" Size="14"/><TextBlock Text="Сообщить о проблеме"/></StackPanel></Button>
            <Button Command="{Binding DeleteCmd}" Padding="18,9"><StackPanel Orientation="Horizontal" Spacing="8"><Icon Glyph="E74D" Size="14" Foreground="#E5484D"/><TextBlock Text="Удалить"/></StackPanel></Button>
          </StackPanel>
        </Grid>
      </Border>
      <Grid ColumnSpacing="16">
        <Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
        <Border Style="{StaticResource Card}" Padding="24,20" VerticalAlignment="Stretch">
          <StackPanel Spacing="12"><StackPanel Orientation="Horizontal" Spacing="10"><Icon Glyph="E968" Size="16"/><TextBlock Text="Подключение" FontSize="16" FontWeight="SemiBold"/></StackPanel>
            <ItemsControl ItemsSource="{Binding ConnectionRows}"><ItemsControl.ItemTemplate><DataTemplate><Grid Margin="0,5" ColumnSpacing="16"><Grid.ColumnDefinitions><ColumnDefinition Width="200"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions><TextBlock Text="{Binding Key}" Style="{StaticResource Muted}" TextWrapping="Wrap"/><TextBlock Grid.Column="1" Text="{Binding Value}" IsTextSelectionEnabled="True" TextWrapping="Wrap"/></Grid></DataTemplate></ItemsControl.ItemTemplate></ItemsControl>
          </StackPanel>
        </Border>
        <Border Grid.Column="1" Style="{StaticResource Card}" Padding="24,20" VerticalAlignment="Stretch">
          <StackPanel Spacing="12"><StackPanel Orientation="Horizontal" Spacing="10"><Icon Glyph="E774" Size="16"/><TextBlock Text="Протокол и ядро" FontSize="16" FontWeight="SemiBold"/></StackPanel>
            <ItemsControl ItemsSource="{Binding ProtocolRows}"><ItemsControl.ItemTemplate><DataTemplate><Grid Margin="0,5" ColumnSpacing="16"><Grid.ColumnDefinitions><ColumnDefinition Width="200"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions><TextBlock Text="{Binding Key}" Style="{StaticResource Muted}" TextWrapping="Wrap"/><TextBlock Grid.Column="1" Text="{Binding Value}" IsTextSelectionEnabled="True" TextWrapping="Wrap"/></Grid></DataTemplate></ItemsControl.ItemTemplate></ItemsControl>
          </StackPanel>
        </Border>
      </Grid>
      <Grid ColumnSpacing="16" Visibility="{Vis HasQuality}">
        <Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
        <Border Style="{StaticResource Card}" Padding="24,20" VerticalAlignment="Stretch">
          <StackPanel Spacing="12"><StackPanel Orientation="Horizontal" Spacing="10"><Icon Glyph="E9D9" Size="16"/><TextBlock Text="Качество сервера" FontSize="16" FontWeight="SemiBold"/></StackPanel>
            <StackPanel Orientation="Horizontal" Spacing="10"><Ellipse Width="10" Height="10" Fill="{Brush PingBrush QualityKind}" VerticalAlignment="Center"/><TextBlock Text="{Binding QualityWord}" FontSize="22" FontWeight="SemiBold"/></StackPanel>
            <ItemsControl ItemsSource="{Binding QualityRows}"><ItemsControl.ItemTemplate><DataTemplate><Grid Margin="0,5" ColumnSpacing="16"><Grid.ColumnDefinitions><ColumnDefinition Width="200"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions><TextBlock Text="{Binding Key}" Style="{StaticResource Muted}" TextWrapping="Wrap"/><TextBlock Grid.Column="1" Text="{Binding Value}" TextWrapping="Wrap"/></Grid></DataTemplate></ItemsControl.ItemTemplate></ItemsControl>
            <TextBlock Text="{Binding QualityFrom}" Style="{StaticResource Muted}" FontSize="12"/>
          </StackPanel>
        </Border>
        <Border Grid.Column="1" Style="{StaticResource Card}" Padding="24,20" VerticalAlignment="Stretch">
          <StackPanel Spacing="12"><StackPanel Orientation="Horizontal" Spacing="10"><Icon Glyph="E7F4" Size="16"/><TextBlock Text="У вас на этом сервере" FontSize="16" FontWeight="SemiBold"/></StackPanel>
            <TextBlock Text="{Binding OwnTitle}" FontSize="22" FontWeight="SemiBold" TextWrapping="Wrap"/>
            <ItemsControl ItemsSource="{Binding OwnRows}"><ItemsControl.ItemTemplate><DataTemplate><Grid Margin="0,5" ColumnSpacing="16"><Grid.ColumnDefinitions><ColumnDefinition Width="200"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions><TextBlock Text="{Binding Key}" Style="{StaticResource Muted}" TextWrapping="Wrap"/><TextBlock Grid.Column="1" Text="{Binding Value}" TextWrapping="Wrap"/></Grid></DataTemplate></ItemsControl.ItemTemplate></ItemsControl>
            <TextBlock Text="Считает программа, хранится 30 дней на этом компьютере" Style="{StaticResource Muted}" FontSize="12" TextWrapping="Wrap"/>
          </StackPanel>
        </Border>
      </Grid>
      <Border Style="{StaticResource Card}" Padding="24,20" Visibility="{Vis HasBreaks}">
        <StackPanel Spacing="8"><Grid><TextBlock Text="Последние обрывы" FontSize="16" FontWeight="SemiBold" VerticalAlignment="Center"/><Button Content="Все обрывы" Command="{Binding AllBreaksCmd}" HorizontalAlignment="Right" Padding="16,6"/></Grid>
          <ItemsControl ItemsSource="{Binding LastBreaks}"><ItemsControl.ItemTemplate><DataTemplate><Grid Height="38" ColumnSpacing="12"><Grid.ColumnDefinitions><ColumnDefinition Width="140"/><ColumnDefinition Width="100"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions><TextBlock Text="{Binding When}" VerticalAlignment="Center"/><TextBlock Grid.Column="1" Text="{Binding Length}" VerticalAlignment="Center"/><StackPanel Grid.Column="2" Orientation="Horizontal" VerticalAlignment="Center"><Ellipse Width="8" Height="8" Fill="{Brush PingBrush Kind}" Margin="0,0,8,0"/><TextBlock Text="{Binding End}"/></StackPanel></Grid></DataTemplate></ItemsControl.ItemTemplate></ItemsControl>
        </StackPanel>
      </Border>
      <Border Style="{StaticResource Card}" Padding="24,20">
        <StackPanel Spacing="12"><StackPanel Orientation="Horizontal" Spacing="10"><Icon Glyph="E946" Size="16"/><TextBlock Text="Источник" FontSize="16" FontWeight="SemiBold"/></StackPanel>
          <ItemsControl ItemsSource="{Binding SourceRows}"><ItemsControl.ItemTemplate><DataTemplate><Grid Margin="0,5" ColumnSpacing="16"><Grid.ColumnDefinitions><ColumnDefinition Width="200"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions><TextBlock Text="{Binding Key}" Style="{StaticResource Muted}" TextWrapping="Wrap"/><TextBlock Grid.Column="1" Text="{Binding Value}" IsTextSelectionEnabled="True" TextWrapping="Wrap"/></Grid></DataTemplate></ItemsControl.ItemTemplate></ItemsControl>
        </StackPanel>
      </Border>
      <Border Style="{StaticResource Card}" Padding="24,20">
        <StackPanel Spacing="14"><StackPanel Orientation="Horizontal" Spacing="10"><Icon Glyph="E81C" Size="16"/><TextBlock Text="История измерений" FontSize="16" FontWeight="SemiBold"/></StackPanel>
          <TextBlock Text="{Binding History.StabilityLine}" TextWrapping="Wrap"/>
          <TextBlock Text="Об этом сервере ещё ничего не измерено. Нажмите «Проверить пинг» выше или «Найти рабочий» на странице серверов: числа появятся здесь и останутся." Style="{StaticResource Muted}" TextWrapping="Wrap" Visibility="{Vis History.Empty}"/>
          <StackPanel Spacing="6" Visibility="{Vis History.HasPing}"><TextBlock Text="{Binding History.PingTitle}" Style="{StaticResource Muted}"/><ctl:HistoryChart Series="{Binding History.Ping}" Mode="line"/></StackPanel>
          <StackPanel Spacing="6" Visibility="{Vis History.HasSpeed}"><TextBlock Text="{Binding History.SpeedTitle}" Style="{StaticResource Muted}"/><ctl:HistoryChart Series="{Binding History.Speed}" Mode="line"/></StackPanel>
          <StackPanel Spacing="6" Visibility="{Vis History.HasSessions}"><TextBlock Text="{Binding History.SessionsTitle}" Style="{StaticResource Muted}"/><ctl:HistoryChart Series="{Binding History.Sessions}" Mode="bars"/></StackPanel>
        </StackPanel>
      </Border>
      <Border Style="{StaticResource Card}" Padding="24,20" Visibility="{Vis History.HasAny}">
        <StackPanel Spacing="10"><StackPanel Orientation="Horizontal" Spacing="10"><Icon Glyph="E8A5" Size="16"/><TextBlock Text="Все измерения и соединения" FontSize="16" FontWeight="SemiBold"/><TextBlock Text="{Binding History.Total}" Style="{StaticResource Muted}" VerticalAlignment="Center"/></StackPanel>
          <Grid ColumnSpacing="12"><Grid.ColumnDefinitions><ColumnDefinition Width="110"/><ColumnDefinition Width="110"/><ColumnDefinition Width="230"/><ColumnDefinition Width="170"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
            <TextBlock Text="Когда" Style="{StaticResource Muted}"/><TextBlock Grid.Column="1" Text="Что" Style="{StaticResource Muted}"/><TextBlock Grid.Column="2" Text="Результат" Style="{StaticResource Muted}"/><TextBlock Grid.Column="3" Text="Откуда" Style="{StaticResource Muted}"/><TextBlock Grid.Column="4" Text="Примечание" Style="{StaticResource Muted}"/></Grid>
          <ItemsControl ItemsSource="{Binding History.Rows}"><ItemsControl.ItemTemplate><DataTemplate>
            <Grid ColumnSpacing="12" Margin="0,3"><Grid.ColumnDefinitions><ColumnDefinition Width="110"/><ColumnDefinition Width="110"/><ColumnDefinition Width="230"/><ColumnDefinition Width="170"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
              <TextBlock Text="{Binding Time}" Style="{StaticResource Mono}"/><TextBlock Grid.Column="1" Text="{Binding What}"/><TextBlock Grid.Column="2" Text="{Binding Value}" FontWeight="SemiBold" TextTrimming="CharacterEllipsis"/><TextBlock Grid.Column="3" Text="{Binding Route}" Style="{StaticResource Muted}"/><TextBlock Grid.Column="4" Text="{Binding Note}" Style="{StaticResource Muted}" TextTrimming="CharacterEllipsis"/></Grid>
          </DataTemplate></ItemsControl.ItemTemplate></ItemsControl>
        </StackPanel>
      </Border>
    </StackPanel>
  </ScrollViewer>
</UserControl>
