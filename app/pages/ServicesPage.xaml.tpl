<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <Grid Margin="36,12,36,20">
    <Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="*"/></Grid.RowDefinitions>
    <PageHeader Title="Сервисы" Sub="Закрепите сервер за сервисом или оставьте «Авто»">
      <Button Content="Выбрать сервер…" Command="{Binding PinCmd}" Style="{StaticResource PrimaryButton}" Margin="0,0,8,0" Padding="16,6"/>
      <Button Content="Снять закрепление" Command="{Binding UnpinCmd}" Padding="14,6"/>
    </PageHeader>
    <ListView Grid.Row="1" ItemsSource="{Binding Services}" SelectedItem="{Binding SelectedService, Mode=TwoWay}" SelectionMode="Single">
      <ListView.ItemTemplate><DataTemplate>
        <Grid Height="72" MinWidth="600"><Grid.ColumnDefinitions><ColumnDefinition Width="56"/><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
          <Border Width="40" Height="40" CornerRadius="10" Background="#22808080" HorizontalAlignment="Left"><TextBlock FontFamily="Segoe Fluent Icons, Segoe MDL2 Assets" Text="{Binding Glyph}" FontSize="18" HorizontalAlignment="Center" VerticalAlignment="Center"/></Border>
          <StackPanel Grid.Column="1" VerticalAlignment="Center"><TextBlock Text="{Binding Title}" FontSize="15" FontWeight="SemiBold"/><TextBlock Text="{Binding Domains}" Style="{StaticResource Muted}"/></StackPanel>
          <Border Grid.Column="2" Style="{StaticResource Pill}" VerticalAlignment="Center" Margin="0,0,10,0" Padding="12,5"><TextBlock Text="{Binding ServerText}"/></Border>
        </Grid></DataTemplate></ListView.ItemTemplate>
    </ListView>
  </Grid>
</UserControl>
