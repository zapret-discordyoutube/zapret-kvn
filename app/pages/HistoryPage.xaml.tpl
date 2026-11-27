<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <Grid Margin="36,12,36,20">
    <Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="*"/></Grid.RowDefinitions>
    <PageHeader Title="История" Sub="{Binding HistoryTotal}"><ComboBox ItemsSource="{Binding RangeNames}" SelectedIndex="{Binding HistRange, Mode=TwoWay}" Width="160"/></PageHeader>
    <Grid Grid.Row="1"><Grid.ColumnDefinitions><ColumnDefinition Width="300"/><ColumnDefinition Width="16"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
      <Border Style="{StaticResource Card}"><Grid><Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="*"/></Grid.RowDefinitions>
        <TextBlock Text="Процессы" Style="{StaticResource Section}" Margin="0,0,0,8"/>
        <ItemsControl Grid.Row="1" ItemsSource="{Binding Procs}"><ItemsControl.ItemTemplate><DataTemplate>
          <StackPanel Margin="0,0,0,12"><Grid><TextBlock Text="{Binding Name}" FontWeight="SemiBold"/><TextBlock Text="{Binding Traffic}" HorizontalAlignment="Right"/></Grid><ProgressBar Value="{Binding Share, Mode=OneWay}" Maximum="1" Margin="0,6,0,4"/><TextBlock Text="{Binding Route}" Style="{StaticResource Muted}" Foreground="{Brush RouteBrush Route}"/></StackPanel>
        </DataTemplate></ItemsControl.ItemTemplate></ItemsControl></Grid></Border>
      <Border Grid.Column="2" Style="{StaticResource Card}" Padding="6"><Grid><Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="*"/></Grid.RowDefinitions>
        <Grid Margin="20,10,14,4"><Grid.ColumnDefinitions><ColumnDefinition Width="104"/><ColumnDefinition Width="*"/><ColumnDefinition Width="64"/><ColumnDefinition Width="112"/><ColumnDefinition Width="82"/><ColumnDefinition Width="72"/></Grid.ColumnDefinitions>
          <TextBlock Text="Дата" Style="{StaticResource Muted}"/><TextBlock Grid.Column="1" Text="Сервер" Style="{StaticResource Muted}"/><TextBlock Grid.Column="2" Text="Режим" Style="{StaticResource Muted}"/><TextBlock Grid.Column="3" Text="Длительность" Style="{StaticResource Muted}"/><TextBlock Grid.Column="4" Text="Загрузка" Style="{StaticResource Muted}"/><TextBlock Grid.Column="5" Text="Отдача" Style="{StaticResource Muted}"/></Grid>
        <ListView Grid.Row="1" ItemsSource="{Binding History}" SelectionMode="None"><ListView.ItemTemplate><DataTemplate>
          <Grid Height="38"><Grid.ColumnDefinitions><ColumnDefinition Width="92"/><ColumnDefinition Width="*"/><ColumnDefinition Width="64"/><ColumnDefinition Width="112"/><ColumnDefinition Width="82"/><ColumnDefinition Width="72"/></Grid.ColumnDefinitions>
            <TextBlock Text="{Binding Date}" VerticalAlignment="Center"/><TextBlock Grid.Column="1" Text="{Binding Server}" VerticalAlignment="Center" TextTrimming="CharacterEllipsis"/><TextBlock Grid.Column="2" Text="{Binding Mode}" VerticalAlignment="Center"/><TextBlock Grid.Column="3" Text="{Binding Duration}" VerticalAlignment="Center"/><TextBlock Grid.Column="4" Text="{Binding Down}" VerticalAlignment="Center"/><TextBlock Grid.Column="5" Text="{Binding Up}" VerticalAlignment="Center"/></Grid>
        </DataTemplate></ListView.ItemTemplate></ListView></Grid></Border>
    </Grid>
  </Grid>
</UserControl>
